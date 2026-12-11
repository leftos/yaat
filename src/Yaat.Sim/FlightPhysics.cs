using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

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

public static class FlightPhysics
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
    private const double NavArrivalNm = 0.5;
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
        UpdateCommandQueue(aircraft, deltaSeconds, aircraftLookup, options.SpeedCylinders);
        UpdateGroundStationaryTimer(aircraft, deltaSeconds);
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
                Log.LogError(
                    "Aircraft position out of range, skipping declination update: callsign={CS} pos=({Lat},{Lon}) phase={Phase}",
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

    private static void UpdateNavigation(AircraftState aircraft, WeatherProfile? weather, double simTimeSeconds, TurnModel turnModel)
    {
        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        if (RouteRanOut(aircraft, route))
        {
            return;
        }

        if (IsLastTargetTheClearanceLimit(aircraft))
        {
            SlowForClearanceLimit(aircraft, route[0]);
        }

        NavigationTarget nav = route[0];
        double distNm = GeoMath.DistanceNm(aircraft.Position, nav.Position);

        (double threshold, double anticipationNm) = SequencingThreshold(
            aircraft,
            aircraft.Position,
            nav,
            (route.Count >= 2) ? route[1] : null,
            turnModel
        );
        bool inAnticipationZone = (anticipationNm > NavArrivalNm) && (distNm < threshold);
        bool shouldSequence = ShouldSequence(aircraft, route, distNm, inAnticipationZone);

        if (shouldSequence)
        {
            if (SequenceFix(aircraft, route))
            {
                return;
            }

            ApplySequencedFixConstraints(aircraft, route[0]);
        }

        SteerToRouteTarget(aircraft, route, (inAnticipationZone && !shouldSequence), turnModel, (weather, simTimeSeconds));
    }

    /// <summary>
    /// True when there is no route target to steer to this tick: the route is empty, or holds only the clearance-limit
    /// direct while an approach clearance is pending, which then takes over from it.
    /// </summary>
    private static bool RouteRanOut(AircraftState aircraft, List<NavigationTarget> route)
    {
        if (aircraft.Targets.HasRouteToFly)
        {
            return false;
        }

        // A route holding only the clearance-limit direct has run out: a pending approach takes over from it.
        if (aircraft.Approach.PendingClearance is { } pendingEarly)
        {
            aircraft.Targets.StripClearanceLimitDirect();
            ApproachCommandHandler.ActivatePendingApproach(aircraft, pendingEarly);
            return true;
        }

        return route.Count == 0;
    }

    /// <summary>
    /// Sequences the first route target: removes it, records it, fires its AT-fix triggers and applies what the fix's
    /// crossing restores past it. True when that was the route's last fix and the route end has been flown
    /// (<see cref="EndRoute"/>), so there is nothing left to steer to this tick.
    /// </summary>
    private static bool SequenceFix(AircraftState aircraft, List<NavigationTarget> route)
    {
        NavigationTarget sequenced = route[0];

        // Read while the fix is on the route: an enroute transition counts as flown only while one of its own fixes is
        // ahead, so past a transition's last fix the published speed a controller replaced there could not be found.
        CifpSpeedRestriction? viaPublishedSpeed =
            (aircraft.Procedure.ProcedureSpeedsInForce && IsControllerSetSpeed(sequenced))
                ? Commands.NavigationCommandHandler.ViaProcedureSpeedAt(aircraft, sequenced.Name)
                : null;
        route.RemoveAt(0);
        aircraft.Targets.RecordSequencedFix(sequenced);

        // Fire any AT fix triggers in the command queue for this fix. The clearance-limit direct is not a fix the
        // controller cleared: reaching the airport fires no trigger and releases no via bound.
        if (!sequenced.IsClearanceLimitDirect)
        {
            NotifyFixSequenced(aircraft, sequenced.Name);
        }

        RestoreAltitudePastFix(aircraft, sequenced, route);
        ApplySpeedPastFix(aircraft, sequenced, route, viaPublishedSpeed);

        if (route.Count == 0)
        {
            EndRoute(aircraft, sequenced, route);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Restores altitude from the sequenced fix's revert fields when it was a constrained fix; otherwise releases the climb
    /// ceiling and descent floor the fix held, except at the clearance-limit direct.
    /// </summary>
    private static void RestoreAltitudePastFix(AircraftState aircraft, NavigationTarget sequenced, List<NavigationTarget> route)
    {
        if (sequenced.RevertAltitude is not null)
        {
            aircraft.Targets.TargetAltitude = sequenced.RevertAltitude;
            aircraft.Targets.AssignedAltitude = sequenced.RevertAssignedAltitude;
            aircraft.Targets.DesiredVerticalRate = null;
        }
        else if (!sequenced.IsClearanceLimitDirect)
        {
            ReleaseClimbCeilingPastFix(aircraft, sequenced, route);
            ReleaseDescentFloorPastFix(aircraft, sequenced, route);
        }
    }

    /// <summary>
    /// The speed past the sequenced fix: its reverts (<see cref="RestoreSpeedPastFix"/>), the end of a controller's crossing
    /// speed under a via clearance, the published speed crossed, and the crossed restriction kept as a bound
    /// (<see cref="PublishCrossedSpeedBound"/>).
    /// </summary>
    private static void ApplySpeedPastFix(
        AircraftState aircraft,
        NavigationTarget sequenced,
        List<NavigationTarget> route,
        CifpSpeedRestriction? viaPublishedSpeed
    )
    {
        // Read while the fix still carries it: a resume written with the crossing ends its speed at the fix, so the
        // crossing must not leave that speed as a ceiling — not even where the reverts are cleared instead of applied.
        bool resumesAtFix = sequenced.RevertResume is not null;
        RestoreSpeedPastFix(aircraft, sequenced, route);

        // Under a via clearance a crossing speed the controller set ends at its fix (7110.65 5-7-2.e), and a speed the
        // procedure publishes there is still the speed crossed (5-7-1.e NOTE, 5-7-1.g NOTE 3). With no via clearance
        // the crossing speed holds until ATC ends it.
        bool controllerCrossingEnds = aircraft.Procedure.ProcedureSpeedsInForce && IsControllerSetSpeed(sequenced);
        CifpSpeedRestriction? crossedRestriction = sequenced.SpeedRestriction;
        if (controllerCrossingEnds)
        {
            crossedRestriction = viaPublishedSpeed;
            MoveAssignedSpeedPastControllerCrossing(aircraft, sequenced, route);
        }

        if (controllerCrossingEnds || !IsControllerSetSpeed(sequenced))
        {
            RecordCrossedPublishedSpeed(aircraft, crossedRestriction, sequenced);
        }

        PublishCrossedSpeedBound(aircraft, sequenced, crossedRestriction, resumesAtFix, controllerCrossingEnds);
    }

    /// <summary>
    /// AIM 5-4-1 NOTE 2 / 7110.65 §5-7-1.g NOTE 3: once at a "cross at" speed the pilot maintains it until ATC reassigns or
    /// the approach speed takes over. Publishes the crossed restriction as a bound so the auto altitude-band schedule cannot
    /// accelerate the aircraft back to default cruise while flying the remaining (often unrestricted) fixes. An explicit ATC
    /// speed wins and is left untouched, and so does a Mach the fix restores (RestoreMachPastFix), which decides the speed
    /// past it as an explicit one does, and an RNS, RPS or DSR given with the crossing (RevertResume), which ends the
    /// crossing speed at the fix.
    /// </summary>
    private static void PublishCrossedSpeedBound(
        AircraftState aircraft,
        NavigationTarget sequenced,
        CifpSpeedRestriction? crossedRestriction,
        bool resumesAtFix,
        bool controllerCrossingEnds
    )
    {
        if (
            (crossedRestriction is not { } crossedSpeed)
            || aircraft.Targets.HasExplicitSpeedCommand
            || (sequenced.RevertMach is not null)
            || resumesAtFix
        )
        {
            return;
        }

        ApplyCrossedSpeedBound(aircraft, crossedSpeed, controllerCrossingEnds);
    }

    /// <summary>The crossed speed as a floor ("at or above") or a ceiling past the fix; a controller's ceiling is remembered.</summary>
    private static void ApplyCrossedSpeedBound(AircraftState aircraft, CifpSpeedRestriction crossedSpeed, bool controllerCrossingEnds)
    {
        if (crossedSpeed.Type == CifpSpeedRestrictionType.AtOrAbove)
        {
            // A "cross at or above" speed is a minimum (ARINC 424 speed-descriptor coding;
            // the phraseology analogue is 7110.65 §5-7-2.a.2, "maintain (speed) knots or
            // greater"). Publish it as a floor so the aircraft holds at or above it past
            // the fix — never a ceiling that would cap it to the minimum.
            aircraft.Targets.SpeedFloor = aircraft.Targets.SpeedFloor is { } existingFloor
                ? Math.Max(existingFloor, crossedSpeed.SpeedKts)
                : crossedSpeed.SpeedKts;
            return;
        }

        double ceilingKts = ClampFixSpeedToApproachFloor(aircraft, crossedSpeed.SpeedKts);
        aircraft.Targets.SpeedCeiling = aircraft.Targets.SpeedCeiling is { } existingCeiling ? Math.Min(existingCeiling, ceilingKts) : ceilingKts;

        if (controllerCrossingEnds)
        {
            aircraft.Procedure.LastProcedureSpeedKts = ceilingKts;
        }
    }

    /// <summary>
    /// Steers toward the first route target. A course-to-fix leg tracks its course into the fix (the ARINC 424 HM leg's
    /// inbound; <see cref="CourseToFixHeading"/>) rather than a bearing to it. Any other target is flown on the bearing
    /// (<see cref="SteeringBearing"/>) corrected for wind, so the aircraft flies a straight ground track, not a pursuit curve.
    /// PreferredTurnDirection is not cleared here: it is cleared when the heading is reached (UpdateHeading snap) or when the
    /// route is exhausted, since clearing it every tick would stomp on a departure phase's (TRDCT/TLDCT) before the turn.
    /// </summary>
    private static void SteerToRouteTarget(
        AircraftState aircraft,
        List<NavigationTarget> route,
        bool arcBlend,
        TurnModel turnModel,
        (WeatherProfile? Weather, double SimTimeSeconds) wind
    )
    {
        NavigationTarget nav = route[0];
        if (nav.InboundCourseTrueDeg is { } inboundCourse)
        {
            aircraft.Targets.TargetTrueHeading = CourseToFixHeading(
                aircraft,
                nav.Position,
                new TrueHeading(inboundCourse),
                wind.Weather,
                wind.SimTimeSeconds
            );
            return;
        }

        double bearing = SteeringBearing(aircraft, route, arcBlend, turnModel);
        double wca =
            ((!aircraft.IsOnGround) && (aircraft.IndicatedAirspeed > 0))
                ? WindCorrectionAngleDeg(aircraft, wind.Weather, bearing, wind.SimTimeSeconds)
                : 0;
        aircraft.Targets.TargetTrueHeading = new TrueHeading(bearing + wca);
    }

    /// <summary>
    /// What the aircraft flies once the last fix of its route is sequenced: a pending approach takes over, else the last
    /// procedure speed stays a ceiling and the route-end lateral (<see cref="ApplyRouteEndLateral"/>) is flown.
    /// </summary>
    private static void EndRoute(AircraftState aircraft, NavigationTarget sequenced, List<NavigationTarget> route)
    {
        if (aircraft.Approach.PendingClearance is { } pending)
        {
            ApproachCommandHandler.ActivatePendingApproach(aircraft, pending);
            return;
        }

        // AIM 5-4-1 NOTE 2: after the procedure's terminating fix the pilot
        // maintains the last published speed until ATC intervenes. Publish
        // it as a ceiling so the auto speed schedule cannot accelerate the
        // aircraft above it. An explicit ATC speed (HasExplicitSpeedCommand)
        // wins — leave the procedural memory aside in that case.
        if (!aircraft.Targets.HasExplicitSpeedCommand && aircraft.Procedure.LastProcedureSpeedKts is { } lastProcSpeed)
        {
            // Lowering only, like the crossed-restriction stamp above: a ceiling another source already set
            // lower is a constraint in its own right and the procedural memory must not raise it.
            aircraft.Targets.SpeedCeiling = aircraft.Targets.SpeedCeiling is { } existingProcCeiling
                ? Math.Min(existingProcCeiling, lastProcSpeed)
                : lastProcSpeed;
        }

        ApplyRouteEndLateral(aircraft, sequenced, route);
        aircraft.Targets.PreferredTurnDirection = null;
        ClearProcedureState(aircraft);
    }

    /// <summary>
    /// Whether the first route target is sequenced this tick. A course-to-fix target
    /// (<see cref="NavigationTarget.InboundCourseTrueDeg"/>) is sequenced at fix passage along its course
    /// (<see cref="PassedFixAlongCourse"/>). Otherwise a fly-by with anticipation waits until the aircraft has passed abeam
    /// the waypoint (along-track goes non-negative along the next leg bearing), and a fly-over or last waypoint is
    /// sequenced within <see cref="NavArrivalNm"/>.
    /// </summary>
    private static bool ShouldSequence(AircraftState aircraft, List<NavigationTarget> route, double distNm, bool inAnticipationZone)
    {
        NavigationTarget nav = route[0];
        if (nav.InboundCourseTrueDeg is { } inboundCourse)
        {
            return PassedFixAlongCourse(aircraft, nav.Position, new TrueHeading(inboundCourse));
        }

        if (inAnticipationZone && (route.Count >= 2))
        {
            double nextLegBearing = GeoMath.BearingTo(nav.Position, route[1].Position);
            double alongTrack = GeoMath.AlongTrackDistanceNmRaw(aircraft.Position, nav.Position, nextLegBearing);
            return (alongTrack >= 0);
        }

        return distNm < NavArrivalNm;
    }

    /// <summary>
    /// The true bearing the aircraft steers toward the first route target: the tangent of the inscribed fly-by turn when
    /// <paramref name="arcBlend"/> (inside the anticipation zone, not yet sequenced, with a next fix), else the bearing to it.
    /// </summary>
    private static double SteeringBearing(AircraftState aircraft, List<NavigationTarget> route, bool arcBlend, TurnModel turnModel)
    {
        NavigationTarget nav = route[0];
        if (arcBlend && (route.Count >= 2))
        {
            // Arc-blended steering: compute tangent heading along inscribed turn circle
            double currentLegBearing = GeoMath.BearingTo(aircraft.Position, nav.Position);
            double nextLegBearing = GeoMath.BearingTo(nav.Position, route[1].Position);
            FlyByTurn turn = FlyByTurnFor(aircraft, currentLegBearing, nextLegBearing, turnModel);
            return ComputeArcBlendedHeading(aircraft.Position, nav.Position, turn);
        }

        return GeoMath.BearingTo(aircraft.Position, nav.Position);
    }

    /// <summary>
    /// The heading that tracks <paramref name="course"/> into <paramref name="fix"/> (a course-to-fix leg; AIM 5-3-8.j.3(a)-(b),
    /// j.4(a), j.8(c) for a hold's inbound leg): the course, corrected toward the course line by the cross-track error
    /// (<see cref="CourseLineSteering"/>), plus the wind correction angle for the course
    /// (<see cref="WindCorrectionAngleDeg"/>), so a crosswind leaves no standing offset from the line.
    /// </summary>
    internal static TrueHeading CourseToFixHeading(
        AircraftState aircraft,
        LatLon fix,
        TrueHeading course,
        WeatherProfile? weather,
        double simTimeSeconds
    )
    {
        TrueHeading toLine = CourseLineSteering.HeadingToward(aircraft.Position, fix, course);
        return new TrueHeading(toLine.Degrees + WindCorrectionAngleDeg(aircraft, weather, course.Degrees, simTimeSeconds));
    }

    /// <summary>
    /// The wind correction angle, in degrees, that holds <paramref name="courseTrueDeg"/> at the aircraft's present airspeed
    /// in the wind at its position and altitude: positive crabs right. Zero with no weather.
    /// </summary>
    internal static double WindCorrectionAngleDeg(AircraftState aircraft, WeatherProfile? weather, double courseTrueDeg, double simTimeSeconds)
    {
        if (weather is null)
        {
            return 0;
        }

        double tas = WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
        var at = new WindSamplePoint(aircraft.Position, aircraft.Declination);
        double windPhaseSeconds = WindVariation.PhaseSecondsFor(aircraft.Callsign);
        WindAtAltitude wind = WindInterpolator.GetWindAt(weather, at, aircraft.Altitude, simTimeSeconds, windPhaseSeconds);
        return WindInterpolator.ComputeWindCorrectionAngle(courseTrueDeg, tas, wind.DirectionDeg, wind.SpeedKts);
    }

    /// <summary>
    /// Fix passage on a course-to-fix leg (AIM 5-3-8.g, j.4(b), j.7(a)(2) for a hold's inbound leg): the aircraft is abeam or
    /// past <paramref name="fix"/> measured along <paramref name="course"/> (the along-course distance to the fix has reached
    /// zero) and within <see cref="FixPassageCrossTrackLimitNm"/> of the course line. The cross-track bound keeps a turn
    /// inbound that rolls out abeam or past the fix, well off the course (a leg shorter than the turn diameter), from
    /// counting as passage: the aircraft closes on the course line first, and passes the fix once it is within the bound.
    /// </summary>
    internal static bool PassedFixAlongCourse(AircraftState aircraft, LatLon fix, TrueHeading course) =>
        (GeoMath.AlongTrackDistanceNm(aircraft.Position, fix, course) >= 0)
        && (Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, fix, course)) < FixPassageCrossTrackLimitNm(aircraft));

    /// <summary>
    /// How far off a course-to-fix leg's course line the aircraft may be and still pass its fix: one turn radius at its
    /// ground speed and turn rate (<see cref="TurnRateFor"/>), never less than <see cref="NavArrivalNm"/>.
    /// </summary>
    internal static double FixPassageCrossTrackLimitNm(AircraftState aircraft)
    {
        double turnRateRadPerSec = TurnRateFor(aircraft, AircraftCategorization.Categorize(aircraft.AircraftType)) * Math.PI / 180.0;
        double radiusNm = (aircraft.GroundSpeed / 3600.0) / turnRateRadPerSec;
        return Math.Max(radiusNm, NavArrivalNm);
    }

    /// <summary>
    /// Restores what a fix's crossing speed replaced, once the aircraft sequences past the fix or a route change drops it
    /// (<see cref="Commands.NavigationCommandHandler.ApplyTakenSpeedReverts"/>): SMAX's re-arm past the last crossing the
    /// controller set (<see cref="Commands.NavigationCommandHandler.PlaceSpeedMaxRevert"/>), else the Mach hold, else the
    /// RNS, RPS or DSR given with the crossing (<see cref="Commands.FlightCommandHandler.ApplySpeedResume"/>), else the
    /// plain speed and its assignment. In a hold or inside the final gate nothing is restored and every revert goes.
    /// </summary>
    internal static void RestoreSpeedPastFix(AircraftState aircraft, NavigationTarget sequenced, List<NavigationTarget> route)
    {
        // A hold flies the holding phase's speed and an arrival inside 5 nm final its approach speed (7110.65 §5-7-1.b.4):
        // no revert is applied there, and every revert on the route goes rather than waiting for a fix past the gate.
        if (Commands.FlightCommandHandler.SpeedRevertForbidden(aircraft))
        {
            // The fix just passed is already off the route, so its own reverts go here and the rest with the route.
            Commands.NavigationCommandHandler.ClearSpeedReverts(sequenced);
            Commands.NavigationCommandHandler.DropSpeedReverts(aircraft);
            return;
        }

        if (sequenced.RevertSpeedMax)
        {
            // A later crossing speed the controller set is flown first: SMAX comes back past the last one.
            if (!Commands.NavigationCommandHandler.PlaceSpeedMaxRevert(route))
            {
                Commands.FlightCommandHandler.ArmSpeedMax(aircraft, aircraft.Targets.SpeedCommandIsControllerIssued);
            }

            return;
        }

        if (sequenced.RevertMach is { } revertMach)
        {
            // The Mach hold the fix's speed replaced comes back past the fix, as SMAX's re-arm does.
            RestoreMachPastFix(aircraft, sequenced, revertMach);
            return;
        }

        if (sequenced.RevertResume is { } resume)
        {
            // An RNS, RPS or DSR given with the crossing applies once the crossing is flown.
            Commands.FlightCommandHandler.ApplySpeedResume(aircraft, resume);
            return;
        }

        if ((sequenced.RevertSpeed is not null) || (sequenced.RevertSpeedFloor is not null) || (sequenced.RevertSpeedCeiling is not null))
        {
            aircraft.Targets.TargetSpeed = sequenced.RevertSpeed;
            aircraft.Targets.AssignedSpeed = sequenced.RevertAssignedSpeed;
            // After AssignedSpeed, whose setter clears it: a handed-over Mach restored is still one.
            aircraft.Targets.AssignedSpeedFromMach = sequenced.RevertAssignedSpeedFromMach;
        }

        // A bound comes back only when the capture held one; with none, a bound in force at the fix (a published "at or
        // above" crossed since the CFIX) stays.
        if (sequenced.RevertSpeedFloor is { } floor)
        {
            aircraft.Targets.SpeedFloor = floor;
        }

        if (sequenced.RevertSpeedCeiling is { } ceiling)
        {
            aircraft.Targets.SpeedCeiling = ceiling;
        }
    }

    /// <summary>
    /// Restores the Mach hold a fix's speed replaced once the aircraft sequences past it, as SMAX's re-arm restores SMAX.
    /// At or below <see cref="MachHandOverAltitudeFt"/>, or on a descent below it whose Mach already reaches
    /// <see cref="MachHandOverThresholdKts"/>, <see cref="HandOverMachHold"/> would hand the Mach over on the very
    /// next tick, so the pilot resumes it there as an IAS instead: an assignment when the Mach was an explicit speed
    /// command, a target speed only when nobody assigned it. Otherwise the Mach comes back as a Mach. Either way it carries
    /// the explicit-speed flag it held when the fix's speed replaced it.
    /// </summary>
    private static void RestoreMachPastFix(AircraftState aircraft, NavigationTarget sequenced, double mach)
    {
        aircraft.Targets.SpeedFloor = null;
        aircraft.Targets.SpeedCeiling = null;
        aircraft.Targets.HasExplicitSpeedCommand = sequenced.RevertMachExplicit ?? true;
        if (RestoredMachHandsOver(aircraft, mach))
        {
            double ias = RestoredMachIas(aircraft.AircraftType, mach, aircraft.Altitude);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "{Callsign}: Mach {Mach:F2} restored past {Fix} as {Speed:F0} kt at {Altitude:F0} ft",
                    aircraft.Callsign,
                    mach,
                    sequenced.Name,
                    ias,
                    aircraft.Altitude
                );
            }
            // A Mach nobody assigned (live traffic) resumes as a target speed only, as the handover gives it.
            aircraft.Targets.TargetMach = null;
            aircraft.Targets.AssignedSpeed = aircraft.Targets.HasExplicitSpeedCommand ? ias : null;
            aircraft.Targets.AssignedSpeedFromMach = aircraft.Targets.AssignedSpeed is not null;
            aircraft.Targets.TargetSpeed = ias;
            return;
        }

        aircraft.Targets.TargetMach = mach;
        aircraft.Targets.TargetSpeed = null;
        aircraft.Targets.AssignedSpeed = null;
    }

    /// <summary>
    /// True when the Mach restored past a fix is handed over as an IAS on the restore tick: at or below
    /// <see cref="MachHandOverAltitudeFt"/>, or on a descent below it whose Mach's IAS equivalent already reaches
    /// <see cref="MachHandOverThresholdKts"/>. SMAX keeps its own Mach hold and a helicopter its envelope, as
    /// <see cref="HandOverMachHold"/> does.
    /// </summary>
    private static bool RestoredMachHandsOver(AircraftState aircraft, double mach)
    {
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        if ((cat == AircraftCategory.Helicopter) || aircraft.IsOnGround || aircraft.Targets.SpeedMaxHeld)
        {
            return false;
        }

        return AtOrBelowHandOverAltitude(aircraft)
            || (
                DescendingBelowHandOverAltitude(aircraft)
                && (WindInterpolator.MachToIas(mach, aircraft.Altitude) >= MachHandOverThresholdKts(aircraft.AircraftType, cat, aircraft.Altitude))
            );
    }

    /// <summary>
    /// The IAS a Mach restored past a fix resumes as where the handover would fire: none higher than the profile's FL100
    /// descent speed or Vmo less <see cref="SpeedMaxMarginKts"/>, and none higher than the Mach's own IAS equivalent.
    /// </summary>
    private static double RestoredMachIas(string aircraftType, double mach, double altitudeFt)
    {
        AircraftCategory cat = AircraftCategorization.Categorize(aircraftType);
        double capped = Math.Min(SpeedMaxKts(aircraftType, altitudeFt) ?? double.MaxValue, WindInterpolator.MachToIas(mach, altitudeFt));
        return Math.Round(Math.Min(capped, DescentSpeedKts(aircraftType, cat)));
    }

    /// <summary>
    /// Descent planning, except on a SID (<see cref="AircraftProcedure.SidViaMode"/>), where only climb planning handles
    /// constraints. Under a descend via the step descent targets the next depicted altitude
    /// (<see cref="UpdateDescendViaPlanning"/>); off it the target comes from the descent scan over the route
    /// (<see cref="PlanDescentScan"/>): the cleared altitude above every in-force floor still ahead, at the rate the bounds
    /// before the binding floor need. The rate is published in <see cref="ControlTargets.PlannedVerticalRate"/>, which
    /// <see cref="Update"/> clears before every run of this method: it therefore lives only as long as a constrained fix is
    /// in the route, and a vector that clears the route returns the aircraft to its profile descent rate on the next tick.
    /// </summary>
    private static void UpdateDescentPlanning(AircraftState aircraft, AircraftCategory cat)
    {
        if ((aircraft.IsOnGround) || (aircraft.GroundSpeed <= 0) || (aircraft.Procedure.SidViaMode))
        {
            return;
        }

        // Activate only when some route fix carries an altitude restriction in force
        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        if (!HasInForceAltitudeRestriction(aircraft, route))
        {
            return;
        }

        if (aircraft.Procedure.StarViaMode)
        {
            UpdateDescendViaPlanning(aircraft, cat, route);
            return;
        }

        DescentScanPlan plan = PlanDescentScan(aircraft, cat, route, 0);
        if ((plan.TargetFt is { } target) && (target < aircraft.Altitude))
        {
            aircraft.Targets.TargetAltitude = target;
            double? rate = CrossingTopOfDescentRate(aircraft, cat, route, plan.RateFpm) ?? plan.RateFpm;
            aircraft.Targets.PlannedVerticalRate = DescentRateSigned(rate);
        }
    }

    /// <summary>
    /// The 3:1 rule: a descent loses 300 ft per NM flown, three NM per 1,000 ft (AIM 5-4-2.b's 250-350 ft per NM window). The
    /// top-of-descent planner (<see cref="TopOfDescentRate"/>) flies it, and the generator projects a STAR arrival's
    /// establishment altitude up the same gradient, so spawned and cleared arrivals fly one profile.
    /// </summary>
    internal const double TopOfDescentFtPerNm = 300;

    /// <summary>The top of descent moves one NM earlier per 10 kt the descent must slow by its ceiling's fix.</summary>
    private const double DecelNmPer10Kt = 1;

    /// <summary>
    /// How far below the 3:1 path an aircraft already descending keeps descending rather than levelling, so a small drift
    /// below the path (a groundspeed or sequencing-point change) does not flicker the descent on and off.
    /// </summary>
    private const double TopOfDescentHoldBandNm = 1;

    /// <summary>The most ceilings the top-of-descent scan holds on the stack; a longer route uses the heap.</summary>
    private const int TopOfDescentStackCeilings = 64;

    /// <summary>
    /// One in-force ceiling ahead for the top-of-descent planner (<see cref="TopOfDescentRate"/>): its altitude, the
    /// along-track NM to where its fix sequences (<see cref="SequencingDistanceNm"/>), and the speed the aircraft must be at
    /// by then (<see cref="CeilingSpeedKts"/>; <see cref="double.MaxValue"/> for none).
    /// </summary>
    private readonly record struct TopOfDescentCeiling(double AltitudeFt, double SequencingDistNm, double SpeedKts);

    /// <summary>
    /// The descent rate magnitude (fpm) the top-of-descent planner flies, or 0 to hold level. Each ceiling below the aircraft
    /// puts its top of descent its drop at <see cref="TopOfDescentFtPerNm"/> plus <see cref="DecelNmPer10Kt"/> per 10 kt of
    /// deceleration before where its fix sequences; the aircraft holds level until it is inside the earliest one (within
    /// <see cref="TopOfDescentHoldBandNm"/> while it is already descending). Inside it descends at
    /// <see cref="TopOfDescentFtPerNm"/> over the ground, at least the rate any ceiling needs to be met, capped at
    /// <paramref name="maxRateFpm"/> (<see cref="PlannedDescentMaxRate"/>), with no minimum: a descent from inside the top of
    /// descent starts at once. Floors only bound the target and never trigger a descent, and with no ceiling below the aircraft
    /// it holds level.
    /// </summary>
    private static double TopOfDescentRate(
        AircraftState aircraft,
        ReadOnlySpan<TopOfDescentCeiling> ceilings,
        double groundSpeedKts,
        double maxRateFpm
    )
    {
        double marginNm = double.PositiveInfinity;
        double neededFpm = 0;
        foreach (TopOfDescentCeiling ceiling in ceilings)
        {
            double loseFt = aircraft.Altitude - ceiling.AltitudeFt;
            if (loseFt <= AltitudeSnapFt)
            {
                continue;
            }

            double decelNm = Math.Max(0, aircraft.IndicatedAirspeed - ceiling.SpeedKts) / 10.0 * DecelNmPer10Kt;
            marginNm = Math.Min(marginNm, ceiling.SequencingDistNm - (loseFt / TopOfDescentFtPerNm) - decelNm);
            neededFpm = Math.Max(neededFpm, NeededRate(loseFt, ceiling.SequencingDistNm, groundSpeedKts, maxRateFpm) ?? 0);
        }

        double holdBandNm = (aircraft.VerticalSpeed < 0) ? TopOfDescentHoldBandNm : 0;
        if (marginNm > holdBandNm)
        {
            return 0;
        }

        double pathFpm = TopOfDescentFtPerNm * groundSpeedKts / 60.0;
        return Math.Min(Math.Max(pathFpm, neededFpm), maxRateFpm);
    }

    /// <summary>
    /// The speed the aircraft must be at by a ceiling at <paramref name="ceilingFt"/>: the lowest published speed at or
    /// before its fix (<paramref name="publishedKts"/>), and 250 kt when the descent to it crosses 10,000 ft from above and
    /// 14 CFR 91.117(a) is not waived.
    /// </summary>
    private static double CeilingSpeedKts(AircraftState aircraft, double ceilingFt, double publishedKts)
    {
        bool crossesTenThousand = (ceilingFt < TenThousandFt) && (aircraft.Altitude > TenThousandFt) && !IsSpeedLimitWaived(aircraft);
        return crossesTenThousand ? Math.Min(publishedKts, SpeedLimitBelow10kKts) : publishedKts;
    }

    /// <summary>
    /// The lowest of <paramref name="lowestKts"/> and <paramref name="fix"/>'s published speed, when that applies
    /// (<see cref="PublishedSpeedApplies"/>) and is not a minimum: the speed a descent must slow to by the fix.
    /// </summary>
    private static double LowestSpeedThrough(AircraftState aircraft, NavigationTarget fix, double lowestKts)
    {
        bool applies = PublishedSpeedApplies(fix, aircraft.Targets.HasExplicitSpeedCommand, aircraft.Procedure.SpeedRestrictionsDeleted);
        return (applies && (fix.SpeedRestriction is { Type: not CifpSpeedRestrictionType.AtOrAbove } speed))
            ? Math.Min(lowestKts, speed.SpeedKts)
            : lowestKts;
    }

    /// <summary>
    /// A planned descent rate magnitude as the signed <see cref="ControlTargets.PlannedVerticalRate"/>: 0, never -0, to hold
    /// level.
    /// </summary>
    private static double? DescentRateSigned(double? rateFpm) => rateFpm is { } rate ? ((rate > 0) ? -rate : 0) : null;

    /// <summary>
    /// The top-of-descent rate (<see cref="TopOfDescentRate"/>) for a descent off a via toward a controller's crossing, or
    /// null for a prompt descent: no crossing ahead or a cleared altitude below every one
    /// (<see cref="ClearedBelowEveryCrossing"/>), or a cleared altitude at or above every crossing (within
    /// <see cref="AltitudeSnapFt"/>) with no ceiling below the aircraft. Otherwise every in-force ceiling ahead plans the top
    /// of descent (AIM 4-4-10.e: pilot's discretion until the fix); an "at or above" only bounds. Inside the top of descent
    /// the steeper of the top-of-descent rate and <paramref name="scanRateFpm"/> (the scan's) is flown.
    /// </summary>
    private static double? CrossingTopOfDescentRate(AircraftState aircraft, AircraftCategory cat, List<NavigationTarget> route, double? scanRateFpm)
    {
        if (ClearedBelowEveryCrossing(aircraft, route))
        {
            return null;
        }

        Span<TopOfDescentCeiling> buffer =
            (route.Count <= TopOfDescentStackCeilings) ? stackalloc TopOfDescentCeiling[route.Count] : new TopOfDescentCeiling[route.Count];
        ReadOnlySpan<TopOfDescentCeiling> ceilings = buffer[..CollectCeilings(aircraft, route, buffer)];
        // A cleared altitude at or above every crossing (within the snap) with no ceiling below the aircraft is a descend and
        // maintain the crossings only bound: the descent is prompt (AIM 4-4-10.d). Inside the pilot's-discretion window
        // AIM 4-4-10.e allows (a binding at-or-above floor above the cleared altitude) the sim chooses the prompt descent too.
        // With none cleared the crossings alone bound the target, and an at-or-above never triggers a descent.
        if ((NavigationCommandHandler.ClearedAltitude(aircraft) is not null) && !HasCeilingBelow(aircraft, ceilings))
        {
            return null;
        }

        double standardRate = AircraftPerformance.DescentRate(aircraft.AircraftType, cat, aircraft.Altitude);
        double rate = TopOfDescentRate(aircraft, ceilings, aircraft.GroundSpeed, PlannedDescentMaxRate(aircraft, cat, standardRate));
        return (rate > 0) ? Math.Max(rate, scanRateFpm ?? 0) : 0;
    }

    /// <summary>
    /// Whether no controller's crossing on <paramref name="route"/> bounds the descent: there is none, or the cleared altitude
    /// (<see cref="NavigationCommandHandler.ClearedAltitude"/>) lies more than <see cref="AltitudeSnapFt"/> below the lowest
    /// one (<see cref="LowestCrossingFt"/>), a descend and maintain through every crossing. False with no cleared altitude.
    /// </summary>
    private static bool ClearedBelowEveryCrossing(AircraftState aircraft, List<NavigationTarget> route)
    {
        if (LowestCrossingFt(route) is not { } lowestFt)
        {
            return true;
        }

        return (NavigationCommandHandler.ClearedAltitude(aircraft) is { } cleared) && (cleared - lowestFt < -AltitudeSnapFt);
    }

    /// <summary>The lowest altitude a controller's crossing on <paramref name="route"/> allows (its floor, else its value); null for none.</summary>
    private static double? LowestCrossingFt(List<NavigationTarget> route)
    {
        double? lowestFt = null;
        foreach (NavigationTarget fix in route)
        {
            if (fix.AltitudeRestriction is { Source: CifpAltitudeRestrictionSource.Atc } crossing)
            {
                lowestFt = Math.Min(lowestFt ?? double.MaxValue, DescentFloorFt(crossing) ?? crossing.Altitude1Ft);
            }
        }

        return lowestFt;
    }

    /// <summary>Whether any of <paramref name="ceilings"/> lies more than <see cref="AltitudeSnapFt"/> below the aircraft.</summary>
    private static bool HasCeilingBelow(AircraftState aircraft, ReadOnlySpan<TopOfDescentCeiling> ceilings)
    {
        foreach (TopOfDescentCeiling ceiling in ceilings)
        {
            if (ceiling.AltitudeFt < aircraft.Altitude - AltitudeSnapFt)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Writes the in-force ceilings on <paramref name="route"/> (an at, an at-or-below, a window's top, a glideslope
    /// intercept) into <paramref name="ceilings"/> in route order,
    /// each no lower than a descend via's floor (<see cref="AircraftProcedure.StarViaFloor"/>), and returns how many.
    /// </summary>
    private static int CollectCeilings(AircraftState aircraft, List<NavigationTarget> route, Span<TopOfDescentCeiling> ceilings)
    {
        int count = 0;
        double cumulativeDistNm = 0;
        double publishedKts = double.MaxValue;
        for (int i = 0; i < route.Count; i++)
        {
            cumulativeDistNm += GeoMath.DistanceNm((i == 0) ? aircraft.Position : route[i - 1].Position, route[i].Position);
            publishedKts = LowestSpeedThrough(aircraft, route[i], publishedKts);
            if (TopOfDescentCeilingFt(aircraft, route[i]) is not { } altitudeFt)
            {
                continue;
            }

            double sequencingDistNm = SequencingDistanceNm(aircraft, route, i, cumulativeDistNm);
            ceilings[count++] = new TopOfDescentCeiling(altitudeFt, sequencingDistNm, CeilingSpeedKts(aircraft, altitudeFt, publishedKts));
        }

        return count;
    }

    /// <summary>
    /// The ceiling <paramref name="fix"/>'s in-force restriction puts over a top of descent (<see cref="DescentCeilingFt"/>),
    /// no lower than a descend via's floor; null for none, a floor only, or one not a controller's with
    /// <paramref name="crossingsOnly"/>.
    /// </summary>
    private static double? TopOfDescentCeilingFt(AircraftState aircraft, NavigationTarget fix)
    {
        if (
            (fix.AltitudeRestriction is not { } restriction)
            || (DescentCeilingFt(restriction) is not { } ceilingFt)
            || !AltitudeRestrictionInForce.IsInForce(aircraft, restriction)
        )
        {
            return null;
        }

        return Math.Max(ceilingFt, aircraft.Procedure.StarViaFloor ?? ceilingFt);
    }

    /// <summary>
    /// Step-descent planning under a descend via. The target is the next depicted altitude that calls for a descent
    /// (<see cref="DescendViaTarget"/>), never below a floor still ahead of it, so a window's floor holds until its fix
    /// sequences; the rate is the top-of-descent planner's (<see cref="TopOfDescentRate"/>) over every in-force ceiling ahead,
    /// so the aircraft holds its altitude until the controlling ceiling's top of descent and has no level segment at the top
    /// of a window on the way down (AIM 5-4-1.a.2(a)(1): the descent is at the pilot's discretion).
    /// </summary>
    private static void UpdateDescendViaPlanning(AircraftState aircraft, AircraftCategory cat, List<NavigationTarget> route)
    {
        if (DescendViaTarget(aircraft, route) is not { } target)
        {
            return;
        }

        aircraft.Targets.TargetAltitude = target.AltitudeFt;
        int capacity = route.Count + 1;
        Span<TopOfDescentCeiling> buffer =
            (capacity <= TopOfDescentStackCeilings) ? stackalloc TopOfDescentCeiling[capacity] : new TopOfDescentCeiling[capacity];
        int count = CollectCeilings(aircraft, route, buffer);

        // The via descends to an at-or-above's altitude (the procedure's bottom), so that target plans a top of descent too
        if (route[target.Index].AltitudeRestriction is { Type: CifpAltitudeRestrictionType.AtOrAbove })
        {
            buffer[count++] = ViaTargetCeiling(aircraft, route, target.Index, target.AltitudeFt);
        }

        double standardRate = AircraftPerformance.DescentRate(aircraft.AircraftType, cat, aircraft.Altitude);
        double maxRateFpm = PlannedDescentMaxRate(aircraft, cat, standardRate);
        aircraft.Targets.PlannedVerticalRate = DescentRateSigned(TopOfDescentRate(aircraft, buffer[..count], aircraft.GroundSpeed, maxRateFpm));
    }

    /// <summary>
    /// The depicted altitude the first in-force restriction on <paramref name="route"/> that calls for a descent resolves to
    /// under a descend via, never below the via's floor (<see cref="AircraftProcedure.StarViaFloor"/>) nor below the highest
    /// floor (<see cref="DescentFloorFt"/>) not above the aircraft of an in-force restriction before it, whose fix has not
    /// sequenced. A via clearance flies to the depicted altitudes, so the cleared altitude never meets a bound
    /// (<see cref="ClearedAltitudeMeetingBound"/>) and each restriction resolves as a descent. Returns that altitude and the
    /// route index of its fix; null when none calls for a descent below the aircraft.
    /// </summary>
    private static (double AltitudeFt, int Index)? DescendViaTarget(AircraftState aircraft, List<NavigationTarget> route)
    {
        double floorFt = aircraft.Procedure.StarViaFloor ?? double.MinValue;
        for (int i = 0; i < route.Count; i++)
        {
            if ((route[i].AltitudeRestriction is not { } restriction) || !AltitudeRestrictionInForce.IsInForce(aircraft, restriction))
            {
                continue;
            }

            double targetAlt = Math.Max(ResolveAltitudeRestriction(aircraft, restriction, isDescending: true) ?? double.MaxValue, floorFt);
            if (targetAlt < aircraft.Altitude)
            {
                return (targetAlt, i);
            }

            floorFt = RaisedViaFloor(aircraft, restriction, floorFt);
        }

        return null;
    }

    /// <summary>
    /// <paramref name="floorFt"/> raised to <paramref name="restriction"/>'s floor (<see cref="DescentFloorFt"/>) when that
    /// is not above the aircraft: a floor above it is one it is already under, which bounds nothing it could still descend
    /// through.
    /// </summary>
    private static double RaisedViaFloor(AircraftState aircraft, CifpAltitudeRestriction restriction, double floorFt) =>
        ((DescentFloorFt(restriction) is { } restrictionFloorFt) && (restrictionFloorFt <= aircraft.Altitude + AltitudeSnapFt))
            ? Math.Max(floorFt, restrictionFloorFt)
            : floorFt;

    /// <summary>
    /// The descend via's own at-or-above target at <paramref name="route"/>[<paramref name="index"/>] as a top-of-descent
    /// ceiling at <paramref name="altitudeFt"/>: a via clears the pilot down to that altitude, so the path is planned to it as
    /// to the last constraint, measured to where its fix sequences, with the speed the aircraft must be at by then.
    /// </summary>
    private static TopOfDescentCeiling ViaTargetCeiling(AircraftState aircraft, List<NavigationTarget> route, int index, double altitudeFt)
    {
        double cumulativeDistNm = 0;
        double publishedKts = double.MaxValue;
        for (int i = 0; i <= index; i++)
        {
            cumulativeDistNm += GeoMath.DistanceNm((i == 0) ? aircraft.Position : route[i - 1].Position, route[i].Position);
            publishedKts = LowestSpeedThrough(aircraft, route[i], publishedKts);
        }

        double sequencingDistNm = SequencingDistanceNm(aircraft, route, index, cumulativeDistNm);
        return new TopOfDescentCeiling(altitudeFt, sequencingDistNm, CeilingSpeedKts(aircraft, altitudeFt, publishedKts));
    }

    /// <summary>
    /// Climb planning off a climb via or descend via. The target comes from the climb scan over the route
    /// (<see cref="PlanClimbScan"/>): the cleared or top altitude under every in-force ceiling still ahead, at the rate the
    /// bounds before the binding ceiling need. The rate is published in <see cref="ControlTargets.PlannedVerticalRate"/>,
    /// which <see cref="Update"/> clears before every run of this method: it therefore lives only as long as a constrained
    /// fix is in the route, and a vector that clears the route returns the aircraft to its profile climb rate on the next
    /// tick. A climb via owns its own target (<see cref="ApplyClimbViaAltitude"/>).
    /// </summary>
    private static void UpdateClimbPlanning(AircraftState aircraft, AircraftCategory cat)
    {
        if (aircraft.IsOnGround || aircraft.GroundSpeed <= 0)
        {
            return;
        }

        // When StarViaMode is active, only descent planning handles constraints
        if (aircraft.Procedure.StarViaMode)
        {
            return;
        }

        // A climb via flies to its top altitude at the profile rate, held only under a ceiling still ahead.
        if (ApplyClimbViaAltitude(aircraft))
        {
            return;
        }

        // Activate only when some route fix carries an altitude restriction in force
        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        if (!HasInForceAltitudeRestriction(aircraft, route))
        {
            return;
        }

        ClimbScanPlan plan = PlanClimbScan(aircraft, cat, route, 0);
        if ((plan.TargetFt is { } target) && (target > aircraft.Altitude))
        {
            aircraft.Targets.TargetAltitude = target;
            aircraft.Targets.PlannedVerticalRate = plan.RateFpm;
        }
    }

    /// <summary>Whether some fix on <paramref name="route"/> carries an altitude restriction in force for <paramref name="aircraft"/>.</summary>
    private static bool HasInForceAltitudeRestriction(AircraftState aircraft, List<NavigationTarget> route) =>
        route.Exists(t => (t.AltitudeRestriction is { } r) && AltitudeRestrictionInForce.IsInForce(aircraft, r));

    /// <summary>
    /// What the climb scan plans: the altitude to climb to, null when no bound acted, and the rate the bounds before the
    /// binding ceiling need (null: the profile rate).
    /// </summary>
    private readonly record struct ClimbScanPlan(double? TargetFt, double? RateFpm);

    /// <summary>What one in-force restriction does to the climb scan.</summary>
    private enum ClimbScanStep
    {
        /// <summary>The scan goes on to the next fix.</summary>
        Continue,

        /// <summary>The restriction needs a descent: the scan ends there.</summary>
        NeedsDescent,
    }

    /// <summary>
    /// The scanned route and where the scan started on it, for the published climb via top
    /// (<see cref="NavigationCommandHandler.PublishedClimbViaTopFt"/>) a SID-fallback departure reads lazily.
    /// </summary>
    private readonly record struct ClimbScanRoute(List<NavigationTarget> Route, int Start);

    /// <summary>A climb scan's running state (<see cref="PlanClimbScan"/>).</summary>
    private struct ClimbScanState
    {
        /// <summary>The running target: the cleared or top altitude, lowered by each ceiling ahead, or raised by a floor.</summary>
        public double? TargetFt;

        /// <summary>The steepest rate a bound before the binding ceiling needs.</summary>
        public double? RateFpm;

        /// <summary>Whether any bound acted, so the scan has a target to plan.</summary>
        public bool Acted;

        /// <summary>Whether a ceiling below the running target has bound it: floors beyond wait until its fix sequences.</summary>
        public bool Bound;

        /// <summary>Whether the cleared or top altitude is still to be read (a SID-fallback departure's published climb via top).</summary>
        public bool TopPending;
    }

    /// <summary>
    /// The climb the in-force restrictions on <paramref name="route"/> from <paramref name="start"/> plan, off a climb via
    /// (which <see cref="ApplyClimbViaAltitude"/> owns) and off a descend via. The target is the cleared or top altitude
    /// (<see cref="ClimbClearedOrTopAltitude"/>) under every in-force ceiling still ahead (an at, a glideslope intercept, an
    /// at-or-below, a window's top), up to a nearer restriction that needs a descent, which ends the scan. A ceiling at or
    /// above the running target neither binds nor ends the scan; the first one below it binds, and floors beyond it are not
    /// planned until its fix sequences. Before that, a floor (an at-or-above, a window's bottom, an at) and a bound the
    /// cleared altitude already meets only set the required rate, the steepest one needed winning; a controller's
    /// at-or-above floor above the cleared altitude is complied with and becomes the target. With no cleared or top altitude,
    /// an at or a floor of any source is the altitude to fly, and an at-or-below sets none. The target is null when no bound
    /// acted, so a route whose bounds are all already met leaves the target alone. Shared by the climb planner
    /// (<see cref="UpdateClimbPlanning"/>), fix sequencing (<see cref="ApplyClimbScanAtFix"/>) and the release past a
    /// ceiling's fix (<see cref="ReleaseClimbCeilingPastFix"/>), so the clamp has one judge.
    /// </summary>
    private static ClimbScanPlan PlanClimbScan(AircraftState aircraft, AircraftCategory cat, List<NavigationTarget> route, int start)
    {
        var scanned = new ClimbScanRoute(route, start);
        var state = new ClimbScanState { TargetFt = aircraft.Targets.AssignedAltitude, TopPending = aircraft.Targets.AssignedAltitude is null };
        double standardRate = AircraftPerformance.ClimbRate(aircraft.AircraftType, cat, aircraft.Altitude);
        double cumulativeDistNm = 0;
        for (int i = start; i < route.Count; i++)
        {
            LatLon from = (i == start) ? aircraft.Position : route[i - 1].Position;
            cumulativeDistNm += GeoMath.DistanceNm(from, route[i].Position);
            if ((route[i].AltitudeRestriction is not { } restriction) || !AltitudeRestrictionInForce.IsInForce(aircraft, restriction))
            {
                continue;
            }

            var leg = new ClimbScanLeg(SequencingDistanceNm(aircraft, route, i, cumulativeDistNm), standardRate);
            if (ApplyBoundToClimbScan(aircraft, restriction, leg, scanned, ref state) == ClimbScanStep.NeedsDescent)
            {
                break;
            }
        }

        return new ClimbScanPlan(state.Acted ? state.TargetFt : null, state.RateFpm);
    }

    /// <summary>A scanned fix's distance to where it sequences and the aircraft's standard climb rate.</summary>
    private readonly record struct ClimbScanLeg(double SequencingDistNm, double StandardRate);

    /// <summary>
    /// Applies one in-force restriction to the climb scan's <paramref name="state"/> (<see cref="PlanClimbScan"/>). Each
    /// bound's needed rate is the one that reaches it where its fix sequences: for a bound the cleared altitude meets,
    /// <see cref="BoundCrossingRate"/>; for any other, <see cref="NeededClimbRate"/>.
    /// </summary>
    private static ClimbScanStep ApplyBoundToClimbScan(
        AircraftState aircraft,
        CifpAltitudeRestriction restriction,
        ClimbScanLeg leg,
        ClimbScanRoute scanned,
        ref ClimbScanState state
    )
    {
        if (ClearedAltitudeMeetingBound(aircraft, restriction) is not null)
        {
            ApplyMetBoundToClimbScan(aircraft, restriction, leg, ref state);
            return ClimbScanStep.Continue;
        }

        // Only climbs are planned here; descent is handled by UpdateDescentPlanning. A nearer restriction that needs a
        // descent ends the scan: a climb for one beyond it would undo that descent before its fix.
        bool isDescending = (!aircraft.Procedure.SidViaMode) && (aircraft.Altitude > restriction.Altitude1Ft);
        double? resolved = ResolveAltitudeRestriction(aircraft, restriction, isDescending);
        if ((resolved is { } resolvedFt) && (resolvedFt < aircraft.Altitude - AltitudeSnapFt))
        {
            return ClimbScanStep.NeedsDescent;
        }

        ResolvePendingClimbTop(aircraft, scanned, ref state);
        if (IsClimbCeiling(restriction))
        {
            ApplyCeilingToClimbScan(aircraft, restriction, leg, ref state);
        }
        else
        {
            ApplyFloorToClimbScan(aircraft, restriction, resolved, leg, ref state);
        }

        return ClimbScanStep.Continue;
    }

    /// <summary>
    /// Reads the cleared or top altitude the first time the scan needs it (a SID-fallback departure's published climb via top).
    /// </summary>
    private static void ResolvePendingClimbTop(AircraftState aircraft, ClimbScanRoute scanned, ref ClimbScanState state)
    {
        if (state.TopPending)
        {
            state.TargetFt = ClimbClearedOrTopAltitude(aircraft, scanned.Route, scanned.Start);
            state.TopPending = false;
        }
    }

    /// <summary>A bound the cleared altitude meets before the binding ceiling: it sets the rate that crosses it in time.</summary>
    private static void ApplyMetBoundToClimbScan(
        AircraftState aircraft,
        CifpAltitudeRestriction restriction,
        ClimbScanLeg leg,
        ref ClimbScanState state
    )
    {
        if (state.Bound)
        {
            return;
        }

        state.Acted = true;
        double feetToBound = FeetShortOfBound(aircraft.Altitude, restriction, descending: false);
        if (feetToBound > 0)
        {
            state.RateFpm = SteeperRate(
                state.RateFpm,
                BoundCrossingRate(feetToBound, leg.SequencingDistNm, aircraft.GroundSpeed, leg.StandardRate, leg.StandardRate * 2.0)
            );
        }
    }

    /// <summary>
    /// A ceiling ahead lowers the running target to its value; one below the target binds it. With no cleared or top
    /// altitude an at, or a window whose bottom is above the aircraft, is itself the altitude to fly, and an at-or-below
    /// sets none but still binds. Before the binding, an at's value and a window's bottom set the rate as floors.
    /// </summary>
    private static void ApplyCeilingToClimbScan(
        AircraftState aircraft,
        CifpAltitudeRestriction restriction,
        ClimbScanLeg leg,
        ref ClimbScanState state
    )
    {
        bool wasBound = state.Bound;
        double? floorFt = (restriction.Type == CifpAltitudeRestrictionType.Between) ? restriction.Altitude2Ft : restriction.Altitude1Ft;
        if (state.TargetFt is { } running)
        {
            state.Acted = true;
            if (restriction.Altitude1Ft < running)
            {
                state.TargetFt = restriction.Altitude1Ft;
                state.Bound = true;
            }
        }
        else
        {
            ApplyNoTopCeiling(aircraft, restriction, floorFt, ref state);
        }

        bool hasFloor = restriction.Type is not CifpAltitudeRestrictionType.AtOrBelow;
        if ((!wasBound) && hasFloor && (floorFt is { } f))
        {
            state.RateFpm = SteeperRate(state.RateFpm, FloorRate(aircraft, f, state.TargetFt, leg));
        }
    }

    /// <summary>
    /// A ceiling with no cleared or top altitude: an at or a glideslope intercept targets its value, a window its bottom
    /// when that is above the aircraft; either binds, as does an at-or-below, which sets no target.
    /// </summary>
    private static void ApplyNoTopCeiling(AircraftState aircraft, CifpAltitudeRestriction restriction, double? floorFt, ref ClimbScanState state)
    {
        if (state.Bound)
        {
            return;
        }

        state.Bound = true;
        if (restriction.Type is CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.GlideSlopeIntercept)
        {
            state.TargetFt = restriction.Altitude1Ft;
            state.Acted = true;
        }
        else if ((restriction.Type == CifpAltitudeRestrictionType.Between) && (floorFt is { } lower) && (lower > aircraft.Altitude))
        {
            state.TargetFt = lower;
            state.Acted = true;
        }
    }

    /// <summary>
    /// An at-or-above floor <paramref name="resolved"/> above the aircraft, before the binding ceiling (any other restriction
    /// that is not a ceiling does nothing). With no cleared or top altitude it is the altitude to fly, whoever wrote it; a
    /// controller's floor above the cleared altitude is complied with and becomes the target until its fix sequences; past
    /// it the aircraft flies its assigned altitude (<see cref="ReleaseDescentFloorPastFix"/>). Any other floor only sets the
    /// required rate.
    /// </summary>
    private static void ApplyFloorToClimbScan(
        AircraftState aircraft,
        CifpAltitudeRestriction restriction,
        double? resolved,
        ClimbScanLeg leg,
        ref ClimbScanState state
    )
    {
        if (
            (state.Bound)
            || (restriction.Type != CifpAltitudeRestrictionType.AtOrAbove)
            || (resolved is not { } floor)
            || (floor <= aircraft.Altitude)
        )
        {
            return;
        }

        state.Acted = true;
        if ((state.TargetFt is not { } current) || ((restriction.Source == CifpAltitudeRestrictionSource.Atc) && (floor > current)))
        {
            state.TargetFt = floor;
        }

        state.RateFpm = SteeperRate(state.RateFpm, FloorRate(aircraft, floor, state.TargetFt, leg));
    }

    /// <summary>The rate a floor at <paramref name="floorFt"/> needs, toward no higher than <paramref name="target"/>.</summary>
    private static double? FloorRate(AircraftState aircraft, double floorFt, double? target, ClimbScanLeg leg)
    {
        if (target is not { } t)
        {
            return null;
        }

        return NeededClimbRate(Math.Min(floorFt, t) - aircraft.Altitude, leg.SequencingDistNm, aircraft.GroundSpeed, leg.StandardRate);
    }

    /// <summary>
    /// The climb rate that covers <paramref name="altDelta"/> where the fix sequences, capped at twice
    /// <paramref name="standardRate"/>; no minimum, so a gentle rate if there is plenty of distance. Almost at the sequencing
    /// point the time is floored at one physics tick: on track the required rate holds steady and arrives on the last tick,
    /// never steepening into the level-off. Null when nothing is left to climb.
    /// </summary>
    private static double? NeededClimbRate(double altDelta, double sequencingDistNm, double groundSpeedKts, double standardRate) =>
        NeededRate(altDelta, sequencingDistNm, groundSpeedKts, standardRate * 2.0);

    /// <summary>
    /// The rate magnitude that covers <paramref name="altDelta"/> where the fix sequences, capped at
    /// <paramref name="maxRateFpm"/>; the shared formula of <see cref="NeededClimbRate"/> (twice the standard rate) and the
    /// descent planners (<see cref="PlannedDescentMaxRate"/>). Null when nothing is left to cover.
    /// </summary>
    private static double? NeededRate(double altDelta, double sequencingDistNm, double groundSpeedKts, double maxRateFpm)
    {
        if (altDelta <= 0)
        {
            return null;
        }

        double timeMinutes = sequencingDistNm / (groundSpeedKts / 60.0);
        return Math.Min(altDelta / Math.Max(timeMinutes, 1.0 / 60), maxRateFpm);
    }

    /// <summary>The steeper of two needed climb rates; null when neither is needed.</summary>
    private static double? SteeperRate(double? a, double? b) =>
        (a, b) switch
        {
            ({ } x, { } y) => Math.Max(x, y),
            (null, _) => b,
            _ => a,
        };

    /// <summary>Whether <paramref name="restriction"/> caps a climb: an at, a glideslope intercept, an at-or-below or a window.</summary>
    internal static bool IsClimbCeiling(CifpAltitudeRestriction restriction) =>
        restriction.Type
            is CifpAltitudeRestrictionType.At
                or CifpAltitudeRestrictionType.GlideSlopeIntercept
                or CifpAltitudeRestrictionType.AtOrBelow
                or CifpAltitudeRestrictionType.Between;

    /// <summary>
    /// The altitude a climb scan flies to with nothing capping it, off a climb via: the cleared altitude
    /// (<see cref="ControlTargets.AssignedAltitude"/>), else, for a SID departure released with no controller altitude (its
    /// published altitudes in force through <see cref="AltitudeRestrictionInForce.ProcedureAltitudesInForce"/>'s fallback),
    /// the SID's published climb via top (<see cref="NavigationCommandHandler.PublishedClimbViaTopFt"/>: its highest
    /// ceiling, or FL190 when it has none or a floor sits above it), or the highest in-force published bound on the scanned
    /// fixes when the SID cannot be resolved. Null otherwise.
    /// </summary>
    private static double? ClimbClearedOrTopAltitude(AircraftState aircraft, List<NavigationTarget> route, int start)
    {
        if (aircraft.Targets.AssignedAltitude is { } assigned)
        {
            return assigned;
        }

        if ((!aircraft.Procedure.SidViaMode) || (!AltitudeRestrictionInForce.ProcedureAltitudesInForce(aircraft)))
        {
            return null;
        }

        return NavigationCommandHandler.PublishedClimbViaTopFt(aircraft) ?? HighestInForceProcedureBoundFt(aircraft, route, start);
    }

    /// <summary>
    /// The highest in-force published bound on <paramref name="route"/> from <paramref name="start"/>: a window's top,
    /// any other's value.
    /// </summary>
    private static double? HighestInForceProcedureBoundFt(AircraftState aircraft, List<NavigationTarget> route, int start)
    {
        double? highest = null;
        for (int i = start; i < route.Count; i++)
        {
            if (
                (route[i].AltitudeRestriction is { Source: CifpAltitudeRestrictionSource.Procedure } restriction)
                && AltitudeRestrictionInForce.IsInForce(aircraft, restriction)
            )
            {
                highest = Math.Max(highest ?? 0, Math.Max(restriction.Altitude1Ft, restriction.Altitude2Ft ?? 0));
            }
        }

        return highest;
    }

    /// <summary>
    /// Past the fix of a ceiling that capped the climb, the climb resumes at once to the cleared or top altitude, under the
    /// ceilings on the remaining route (<see cref="PlanClimbScan"/>), when that is above the present altitude
    /// (AIM 5-2-9.e.5). Called only where the fix carries no revert: a crossing's revert decides the altitude past its fix.
    /// </summary>
    private static void ReleaseClimbCeilingPastFix(AircraftState aircraft, NavigationTarget sequenced, List<NavigationTarget> route)
    {
        if (!ReleasesClimbPastFix(aircraft, sequenced))
        {
            return;
        }

        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        double? target = PlanClimbScan(aircraft, cat, route, 0).TargetFt ?? ClimbClearedOrTopAltitude(aircraft, route, 0);
        if ((target is { } climbTo) && (climbTo > aircraft.Altitude))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("{Callsign}: past {Fix}, climb resumes to {Target}", aircraft.Callsign, sequenced.Name, climbTo);
            }
            aircraft.Targets.TargetAltitude = climbTo;
        }
    }

    /// <summary>
    /// Whether <paramref name="sequenced"/> held an in-force climb ceiling a controller or the procedure wrote, off a climb
    /// via (which re-targets itself) and a descend via.
    /// </summary>
    private static bool ReleasesClimbPastFix(AircraftState aircraft, NavigationTarget sequenced) =>
        (!aircraft.Procedure.StarViaMode)
        && (aircraft.Procedure.ClimbViaTargetFt is null)
        && (sequenced.AltitudeRestriction is { } passed)
        && (passed.Source is CifpAltitudeRestrictionSource.Atc or CifpAltitudeRestrictionSource.Procedure)
        && IsClimbCeiling(passed)
        && AltitudeRestrictionInForce.IsInForce(aircraft, passed);

    /// <summary>
    /// What the descent scan plans: the altitude to descend to, null when no bound acted, and the rate magnitude the bounds
    /// before the binding floor need (null: the profile rate).
    /// </summary>
    private readonly record struct DescentScanPlan(double? TargetFt, double? RateFpm);

    /// <summary>
    /// A scanned fix's distance to where it sequences, the least the planner descends toward a bound it has time for
    /// (<see cref="PlannedDescentFloorRate"/>), the most the planner may descend
    /// at (<see cref="PlannedDescentMaxRate"/>), and whether the cleared altitude meets the fix's bound
    /// (<see cref="ClearedAltitudeMeetingBound"/>).
    /// </summary>
    private readonly record struct DescentScanLeg(double SequencingDistNm, double FloorRateFpm, double MaxRateFpm, bool Met);

    /// <summary>A descent scan's running state (<see cref="PlanDescentScan"/>).</summary>
    private struct DescentScanState
    {
        /// <summary>
        /// The running target: the cleared altitude, raised by each floor ahead, lowered by a ceiling or an at below it, or
        /// lowered by an approach floor below it.
        /// </summary>
        public double? TargetFt;

        /// <summary>The highest floor seen so far on the scanned route: no ceiling takes the target below it.</summary>
        public double? FloorFt;

        /// <summary>The steepest rate magnitude a bound before the binding needs.</summary>
        public double? RateFpm;

        /// <summary>Whether any bound acted, so the scan has a target to plan.</summary>
        public bool Acted;

        /// <summary>
        /// Whether the target is bound: by a floor that raised it, by an earlier floor that stopped a ceiling, or, with no
        /// cleared altitude, by the first bound that set it. Ceilings beyond wait until its fix sequences.
        /// </summary>
        public bool Bound;

        /// <summary>The lowest ceiling seen so far on the scanned route: no later floor lifts the target above it.</summary>
        public double? CeilingFt;
    }

    /// <summary>
    /// The descent the in-force restrictions on <paramref name="route"/> from <paramref name="start"/> plan, off a descend
    /// via (<see cref="UpdateDescendViaPlanning"/>) and a SID. Every in-force floor still ahead (an at-or-above, a window's
    /// bottom, an at's or a glideslope intercept's value), met or not, is a lower limit: the aircraft cannot descend below it
    /// and climb back (AIM 4-4-10.e). The target starts at the cleared altitude (<see cref="ControlTargets.AssignedAltitude"/>);
    /// a floor above it raises and binds it, never above an earlier ceiling or at (the nearer restriction is met first,
    /// AIM 4-4-10.a). A ceiling (an at-or-below, a window's top, an at's value) lowers the target to itself, never
    /// below an earlier floor still ahead, which then binds; ceilings beyond the binding wait until its fix sequences, and
    /// those before it set the required rate, the steepest one needed winning. An in-force approach floor below the target
    /// lowers it to that floor unless the cleared altitude meets it (AIM 5-4-6.h.1). With no cleared altitude the first bound
    /// that calls for a descent binds: an at, a glideslope intercept, an at-or-below, a window's top or an approach floor is
    /// the altitude to descend to, and a controller's or a procedure's at-or-above sets none. The target is null when no
    /// bound acted. Shared by the descent
    /// planner (<see cref="UpdateDescentPlanning"/>), fix sequencing (<see cref="ApplyDescendingFixBound"/>) and the release
    /// past a floor's fix (<see cref="ReleaseDescentFloorPastFix"/>), so the clamp has one judge.
    /// </summary>
    private static DescentScanPlan PlanDescentScan(AircraftState aircraft, AircraftCategory cat, List<NavigationTarget> route, int start)
    {
        var state = new DescentScanState { TargetFt = aircraft.Targets.AssignedAltitude };
        double standardRate = AircraftPerformance.DescentRate(aircraft.AircraftType, cat, aircraft.Altitude);
        double floorRateFpm = PlannedDescentFloorRate(aircraft, cat, standardRate);
        double maxRateFpm = PlannedDescentMaxRate(aircraft, cat, standardRate);
        double cumulativeDistNm = 0;
        for (int i = start; i < route.Count; i++)
        {
            LatLon from = (i == start) ? aircraft.Position : route[i - 1].Position;
            cumulativeDistNm += GeoMath.DistanceNm(from, route[i].Position);
            if ((route[i].AltitudeRestriction is not { } restriction) || !AltitudeRestrictionInForce.IsInForce(aircraft, restriction))
            {
                continue;
            }

            var leg = new DescentScanLeg(SequencingDistanceNm(aircraft, route, i, cumulativeDistNm), floorRateFpm, maxRateFpm, Met: false);
            ApplyBoundToDescentScan(aircraft, restriction, leg, ref state);
        }

        return new DescentScanPlan(state.Acted ? state.TargetFt : null, state.RateFpm);
    }

    /// <summary>
    /// Applies one in-force restriction to the descent scan's <paramref name="state"/> (<see cref="PlanDescentScan"/>). Each
    /// bound's needed rate is the one that reaches it where its fix sequences: for a bound the cleared altitude meets,
    /// <see cref="BoundCrossingRate"/>; for any other, <see cref="NeededDescentRate"/>.
    /// </summary>
    private static void ApplyBoundToDescentScan(
        AircraftState aircraft,
        CifpAltitudeRestriction restriction,
        DescentScanLeg leg,
        ref DescentScanState state
    )
    {
        double? cleared = ClearedAltitudeMeetingBound(aircraft, restriction);
        RecordDescentLimits(restriction, ref state);

        // At or below its cleared altitude already, the aircraft has nothing to descend for a bound that altitude meets
        if ((cleared is { } c) && (aircraft.Altitude - c <= AltitudeSnapFt))
        {
            return;
        }

        if (state.TargetFt is null)
        {
            ApplyNoClearedBoundToDescentScan(aircraft, restriction, leg, ref state);
            return;
        }

        DescentScanLeg judged = leg with { Met = cleared is not null };
        ApplyCeilingToDescentScan(aircraft, restriction, judged, ref state);
        ApplyFloorToDescentScan(DescentFloorFt(restriction), ref state);
        ApplyApproachFloorToDescentScan(aircraft, restriction, judged, ref state);
    }

    /// <summary>
    /// Records <paramref name="restriction"/>'s floor and ceiling in the scan's limits, met or not: the highest floor seen so
    /// far and the lowest ceiling.
    /// </summary>
    private static void RecordDescentLimits(CifpAltitudeRestriction restriction, ref DescentScanState state)
    {
        if (DescentFloorFt(restriction) is { } floor)
        {
            state.FloorFt = Math.Max(state.FloorFt ?? floor, floor);
        }

        if (DescentCeilingFt(restriction) is { } ceiling)
        {
            state.CeilingFt = Math.Min(state.CeilingFt ?? ceiling, ceiling);
        }
    }

    /// <summary>The floor <paramref name="restriction"/> puts under a descent: an at-or-above's, an at's, a window's bottom.</summary>
    private static double? DescentFloorFt(CifpAltitudeRestriction restriction) =>
        restriction.Type switch
        {
            CifpAltitudeRestrictionType.AtOrAbove or CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.GlideSlopeIntercept =>
                restriction.Altitude1Ft,
            CifpAltitudeRestrictionType.Between => restriction.Altitude2Ft,
            _ => null,
        };

    /// <summary>The ceiling <paramref name="restriction"/> puts over a descent: an at-or-below's, an at's, a window's top.</summary>
    private static double? DescentCeilingFt(CifpAltitudeRestriction restriction) =>
        restriction.Type is CifpAltitudeRestrictionType.AtOrAbove ? null : restriction.Altitude1Ft;

    /// <summary>
    /// A bound with no cleared altitude and no target yet: the first that calls for a descent sets the target and binds. An
    /// at, a glideslope intercept, an at-or-below or a window's top is the altitude to descend to, never below an earlier
    /// floor still ahead, and so is an approach floor (AIM 5-4-6.h.1); a controller's or a procedure's at-or-above sets none.
    /// </summary>
    private static void ApplyNoClearedBoundToDescentScan(
        AircraftState aircraft,
        CifpAltitudeRestriction restriction,
        DescentScanLeg leg,
        ref DescentScanState state
    )
    {
        double? targetFt =
            (DescentCeilingFt(restriction) is { } ceiling) ? Math.Max(ceiling, state.FloorFt ?? ceiling)
            : (restriction.Source == CifpAltitudeRestrictionSource.Approach) ? state.FloorFt
            : null;
        if ((targetFt is not { } target) || (target >= aircraft.Altitude))
        {
            return;
        }

        state.TargetFt = target;
        state.Acted = true;
        state.Bound = true;
        state.RateFpm = SteeperRate(state.RateFpm, NeededDescentRate(aircraft, target, leg));
    }

    /// <summary>
    /// A ceiling ahead (an at-or-below, a window's top, an at's value) before the binding lowers the running target to
    /// itself, never below an earlier floor still ahead: that floor then binds the target. It sets the rate that reaches its
    /// limit where its fix sequences, for a bound the cleared altitude meets the one that crosses it in time.
    /// </summary>
    private static void ApplyCeilingToDescentScan(
        AircraftState aircraft,
        CifpAltitudeRestriction restriction,
        DescentScanLeg leg,
        ref DescentScanState state
    )
    {
        if ((state.Bound) || (DescentCeilingFt(restriction) is not { } ceiling) || (state.TargetFt is not { } running))
        {
            return;
        }

        double limit = Math.Max(ceiling, state.FloorFt ?? ceiling);
        state.Acted = true;
        state.RateFpm = SteeperRate(state.RateFpm, CeilingRate(aircraft, restriction, limit, leg));
        state.TargetFt = Math.Min(running, limit);
        if (limit > ceiling)
        {
            state.Bound = true;
        }
    }

    /// <summary>
    /// The rate magnitude a ceiling needs: for one the cleared altitude meets, the rate that crosses it in time
    /// (<see cref="BoundCrossingRate"/>); for any other, the one that reaches <paramref name="limitFt"/>
    /// (<see cref="NeededDescentRate"/>).
    /// </summary>
    private static double? CeilingRate(AircraftState aircraft, CifpAltitudeRestriction restriction, double limitFt, DescentScanLeg leg)
    {
        if (!leg.Met)
        {
            return NeededDescentRate(aircraft, limitFt, leg);
        }

        double feetToBound = FeetShortOfBound(aircraft.Altitude, restriction, descending: true);
        return (feetToBound > 0)
            ? BoundCrossingRate(feetToBound, leg.SequencingDistNm, aircraft.GroundSpeed, leg.FloorRateFpm, leg.MaxRateFpm)
            : null;
    }

    /// <summary>
    /// A floor ahead (<paramref name="floorFt"/>: an at-or-above, a window's bottom, an at's value) above the running target
    /// raises and binds it, never above the lowest ceiling or at seen so far: the nearer restriction is met first, and a
    /// floor beyond it waits until that fix sequences. A floor at or below the target acts without binding.
    /// </summary>
    private static void ApplyFloorToDescentScan(double? floorFt, ref DescentScanState state)
    {
        if ((floorFt is not { } floor) || (state.TargetFt is not { } running))
        {
            return;
        }

        state.Acted = true;
        double raised = Math.Min(floor, state.CeilingFt ?? floor);
        if (raised > running)
        {
            state.TargetFt = raised;
            state.Bound = true;
        }
    }

    /// <summary>
    /// An in-force approach floor below the running target, before the binding and not met by the cleared altitude, lowers
    /// it to the highest floor seen (AIM 5-4-6.h.1: on a cleared approach, the aircraft may descend to the minimum altitude
    /// listed for the segment), at the rate that reaches it where its fix sequences. A window the cleared altitude already
    /// meets keeps the cleared altitude.
    /// </summary>
    private static void ApplyApproachFloorToDescentScan(
        AircraftState aircraft,
        CifpAltitudeRestriction restriction,
        DescentScanLeg leg,
        ref DescentScanState state
    )
    {
        if (
            (restriction.Source != CifpAltitudeRestrictionSource.Approach)
            || (leg.Met)
            || (DescentFloorFt(restriction) is null)
            || (state.Bound)
            || (state.FloorFt is not { } floor)
            || (state.TargetFt is not { } running)
            || (floor >= running)
        )
        {
            return;
        }

        state.TargetFt = floor;
        state.RateFpm = SteeperRate(state.RateFpm, NeededDescentRate(aircraft, floor, leg));
    }

    /// <summary>
    /// The descent rate magnitude that reaches <paramref name="toFt"/> where the scanned fix sequences: the same formula as a
    /// climb's (<see cref="NeededClimbRate"/>), capped at <see cref="PlannedDescentMaxRate"/> with no minimum, since how a descent is
    /// flown before the fix is the pilot's choice (AIM 4-4-10.e). Null when nothing is left to descend.
    /// </summary>
    private static double? NeededDescentRate(AircraftState aircraft, double toFt, DescentScanLeg leg) =>
        NeededRate(aircraft.Altitude - toFt, leg.SequencingDistNm, aircraft.GroundSpeed, leg.MaxRateFpm);

    /// <summary>
    /// Past the fix of a floor, the aircraft resumes its cleared altitude at once, above the floors on the remaining route
    /// (<see cref="PlanDescentScan"/>), when that is below the present altitude: an at-or-above is not an altitude to
    /// maintain (AIM 4-4-10.e), so this fires whether the aircraft descended to the floor or climbed to it. Called only where
    /// the fix carries no revert: a crossing's revert decides the altitude past its fix.
    /// </summary>
    private static void ReleaseDescentFloorPastFix(AircraftState aircraft, NavigationTarget sequenced, List<NavigationTarget> route)
    {
        if (!ReleasesDescentPastFix(aircraft, sequenced))
        {
            return;
        }

        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        double? target = PlanDescentScan(aircraft, cat, route, 0).TargetFt ?? aircraft.Targets.AssignedAltitude;
        if ((target is { } descendTo) && (descendTo < aircraft.Altitude))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("{Callsign}: past {Fix}, descent resumes to {Target}", aircraft.Callsign, sequenced.Name, descendTo);
            }
            aircraft.Targets.TargetAltitude = descendTo;
        }
    }

    /// <summary>
    /// Whether <paramref name="sequenced"/> held an in-force descent floor (an at, a glideslope intercept, an at-or-above, a
    /// window) a controller or the procedure wrote, off a descend via, a climb via and a SID.
    /// </summary>
    private static bool ReleasesDescentPastFix(AircraftState aircraft, NavigationTarget sequenced) =>
        (!AltitudeRestrictionInForce.ViaClearanceInForce(aircraft))
        && (!aircraft.Procedure.SidViaMode)
        && (sequenced.AltitudeRestriction is { } passed)
        && (passed.Source is CifpAltitudeRestrictionSource.Atc or CifpAltitudeRestrictionSource.Procedure)
        && (passed.Type != CifpAltitudeRestrictionType.AtOrBelow)
        && AltitudeRestrictionInForce.IsInForce(aircraft, passed);

    /// <summary>
    /// Speed look-ahead planning for procedure fixes. Scans the navigation route for the
    /// first fix with a speed restriction, computes time-to-fix vs acceleration/deceleration
    /// time, and sets TargetSpeed proactively so the aircraft meets the constraint at the fix
    /// rather than reacting after sequencing past it.
    /// </summary>
    private static void UpdateSpeedPlanning(AircraftState aircraft, AircraftCategory cat)
    {
        if (IsSpeedPlanningOff(aircraft))
        {
            return;
        }

        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        if (!aircraft.Targets.HasRouteToFly)
        {
            PlanPendingCrossingSpeed(aircraft, cat);
            return;
        }

        PlanRouteSpeeds(aircraft, cat, route);
    }

    /// <summary>
    /// Plans the first speed-constrained fix on <paramref name="route"/> the planner does not skip. A ceiling-only speed the
    /// aircraft already flies under is skipped (<see cref="SkipsAsCeiling"/>), and every speed planned past it is capped at
    /// the lowest skipped ceiling, so a higher speed beyond never takes the aircraft over a maximum before it.
    /// </summary>
    private static void PlanRouteSpeeds(AircraftState aircraft, AircraftCategory cat, List<NavigationTarget> route)
    {
        bool speedLimitWaived = IsSpeedLimitWaived(aircraft);
        double cumulativeDistNm = GeoMath.DistanceNm(aircraft.Position, route[0].Position);
        int skippedCeilingKts = int.MaxValue;

        for (int i = 0; i < route.Count; i++)
        {
            if (i > 0)
            {
                cumulativeDistNm += GeoMath.DistanceNm(route[i - 1].Position, route[i].Position);
            }

            if ((route[i].SpeedRestriction is not { } restriction) || IsPublishedSpeedOverridden(aircraft, route[i]))
            {
                continue;
            }

            if (SkipsAsCeiling(aircraft, route[i], restriction, speedLimitWaived))
            {
                skippedCeilingKts = Math.Min(skippedCeilingKts, restriction.SpeedKts);
                continue;
            }

            // The constraint holds where the fix sequences, its sequencing threshold before the fix itself.
            double sequencingDistNm = SequencingDistanceNm(aircraft, route, i, cumulativeDistNm);
            CifpSpeedRestriction planned = CappedAtSkippedCeiling(restriction, skippedCeilingKts);
            if (PlanConstraintSpeed(aircraft, cat, planned, sequencingDistNm, IsControllerSetSpeed(route[i])))
            {
                return; // Step planning: only target the first speed-constrained fix
            }
        }

        // No fix speed ahead to plan: on a STAR a published speed reached holds (AIM 5-4-1.a.2(a) NOTE 2); past a SID's last
        // speed the climb schedule takes over (AIM 5-2-9)
        if (aircraft.Procedure.ActiveStarId is not null)
        {
            HoldReachedPublishedSpeed(aircraft);
        }
    }

    /// <summary>
    /// Plans the crossing speed a controller set on the fix of the coded leg a SID departure flies while its route is still
    /// pending (<see cref="Phases.Tower.DepartureProcedurePhase.ActiveLegCrossingSpeed"/>), with the live planner's judge
    /// (<see cref="PlanConstraintSpeed"/>), so the aircraft crosses that fix at it.
    /// </summary>
    private static void PlanPendingCrossingSpeed(AircraftState aircraft, AircraftCategory cat)
    {
        if (
            (aircraft.Phases?.CurrentPhase is not Phases.Tower.DepartureProcedurePhase departure)
            || (departure.ActiveLegCrossingSpeed(aircraft) is not { } crossing)
        )
        {
            return;
        }

        PlanConstraintSpeed(aircraft, cat, crossing.Restriction, crossing.SequencingDistNm, controllerSet: true);
    }

    /// <summary>Whether 14 CFR 91.117's 250 KIAS limit is waived: for the type, or on a military route that waives it.</summary>
    private static bool IsSpeedLimitWaived(AircraftState aircraft) =>
        (AircraftPerformance.IsSpeedLimitWaived(aircraft.AircraftType)) || (aircraft.MilitaryRoute.SpeedLimitWaived);

    /// <summary>
    /// Plans a fix's speed <paramref name="restriction"/>, <paramref name="sequencingDistNm"/> before the point the fix
    /// sequences (<see cref="PlannedConstraintSpeed"/>, then under a Mach hold <see cref="PlanCrossingUnderMach"/>, else
    /// <see cref="PlanFixSpeed"/>). False when the planner skips the restriction (<see cref="IsPlannedSpeedFix"/>).
    /// <paramref name="controllerSet"/> says a controller set the speed (<see cref="IsControllerSetSpeed"/>), an assignment
    /// the aircraft speeds up to at once.
    /// </summary>
    private static bool PlanConstraintSpeed(
        AircraftState aircraft,
        AircraftCategory cat,
        CifpSpeedRestriction restriction,
        double sequencingDistNm,
        bool controllerSet
    )
    {
        (double constraintSpeed, bool floorGivesWay) = PlannedConstraintSpeed(aircraft, restriction, IsSpeedLimitWaived(aircraft));
        if (!IsPlannedSpeedFix(aircraft, restriction, constraintSpeed))
        {
            return false;
        }

        if (aircraft.Targets.TargetMach is { } mach)
        {
            // A published "at or below" above the speed the Mach flies is a maximum only (7110.65 5-7-2), so the Mach keeps
            // flying under it rather than the planner ending the hold to climb to it; a controller-set crossing is an
            // assignment and always plans.
            if (IsMaximumAboveTheMachSpeed(aircraft, restriction, mach, controllerSet))
            {
                return true;
            }

            PlanCrossingUnderMach(aircraft, cat, constraintSpeed, floorGivesWay, sequencingDistNm);
        }
        else
        {
            PlanFixSpeed(
                aircraft,
                cat,
                new FixSpeedPlan(constraintSpeed, restriction.SpeedKts, floorGivesWay, restriction.Type, controllerSet),
                sequencingDistNm
            );
        }

        return true;
    }

    /// <summary>
    /// Whether the speed planner is off: on the ground or not moving, or with the published speeds deleted. Under an
    /// assigned speed it still runs, for controller crossings only.
    /// </summary>
    private static bool IsSpeedPlanningOff(AircraftState aircraft) =>
        (aircraft.IsOnGround) || (aircraft.GroundSpeed <= 0) || (aircraft.Procedure.SpeedRestrictionsDeleted);

    /// <summary>
    /// Whether <paramref name="fix"/>'s speed is a published one an ATC speed overrides, so the planner neither plans it
    /// nor stops at it: an assigned speed outranks a published one (AIM 5-4-1.a.1; 7110.65 5-7-1.f, 5-7-4.c), so a
    /// published fix is neither planned nor hides a controller crossing after it; a controller crossing is an ATC
    /// assignment itself, flown at the assigned speed until its slowdown point. This is the rule
    /// <see cref="ApplyFixSpeedConstraint"/> keeps at sequencing, <see cref="PublishedSpeedApplies"/>. A Mach nobody
    /// assigned is the aircraft's own cruise state, and the published speeds still apply under it (AIM 5-4-1.a.1).
    /// </summary>
    private static bool IsPublishedSpeedOverridden(AircraftState aircraft, NavigationTarget fix) =>
        !PublishedSpeedApplies(fix, aircraft.Targets.HasExplicitSpeedCommand, aircraft.Procedure.SpeedRestrictionsDeleted);

    /// <summary>
    /// Whether the planner plans <paramref name="restriction"/> (planned as <paramref name="constraintSpeed"/>), or
    /// skips past it to the next speed fix.
    /// </summary>
    private static bool IsPlannedSpeedFix(AircraftState aircraft, CifpSpeedRestriction restriction, double constraintSpeed)
    {
        // A minimum ("at or above") restriction must never trigger a deceleration: the
        // aircraft may legally cross faster. Only act on it to accelerate up to the floor
        // when currently slower; otherwise skip it.
        if ((restriction.Type == CifpSpeedRestrictionType.AtOrAbove) && (aircraft.IndicatedAirspeed > constraintSpeed))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// Whether the planner skips <paramref name="fix"/>'s ceiling-only speed (<see cref="IsCeilingOnly"/>): the aircraft flies
    /// the lower of its own speed and the ceiling, so one neither flying nor targeting more than it is never accelerated toward
    /// it, and one faster plans it, slowing at its slowdown point to cross at or below it (7110.65 5-7-1.g NOTE 3).
    /// </summary>
    private static bool SkipsAsCeiling(AircraftState aircraft, NavigationTarget fix, CifpSpeedRestriction restriction, bool speedLimitWaived) =>
        IsCeilingOnly(aircraft, fix)
        && (
            Math.Max(aircraft.IndicatedAirspeed, aircraft.Targets.TargetSpeed ?? 0)
            <= PlannedConstraintSpeed(aircraft, restriction, speedLimitWaived).Speed
        );

    /// <summary><paramref name="restriction"/> with its speed no higher than <paramref name="ceilingKts"/>, a ceiling skipped before it.</summary>
    private static CifpSpeedRestriction CappedAtSkippedCeiling(CifpSpeedRestriction restriction, int ceilingKts) =>
        restriction.SpeedKts > ceilingKts ? restriction with { SpeedKts = ceilingKts } : restriction;

    /// <summary>
    /// Whether <paramref name="fix"/>'s speed is a published one the aircraft treats as a ceiling only, never as a speed to fly
    /// toward (YAAT-146): an "at or below" maximum on an approach fix, where the aircraft flies its own speed under it
    /// (7110.65 5-7-1.d NOTE), or ahead of a follower, whose speed-up would close on the lead it spaces behind; and an "at"
    /// approach speed ahead of a follower, whose in-trail spacing outranks it (AIM 4-4-14.b). A controller's crossing speed is
    /// an assignment and never ceiling-only.
    /// </summary>
    private static bool IsCeilingOnly(AircraftState aircraft, NavigationTarget fix)
    {
        if ((fix.SpeedRestriction is not { } restriction) || IsControllerSetSpeed(fix))
        {
            return false;
        }

        bool following = aircraft.Approach.FollowingCallsign is not null;
        return restriction.Type switch
        {
            CifpSpeedRestrictionType.AtOrBelow => following || IsApproachRouteFix(aircraft, fix),
            CifpSpeedRestrictionType.Mandatory => following && IsApproachRouteFix(aircraft, fix),
            _ => false,
        };
    }

    /// <summary>
    /// Whether <paramref name="fix"/> is an approach fix: any route fix under an active approach clearance, and under a deferred
    /// one (<see cref="AircraftApproachState.PendingClearance"/>) a fix after the connecting fix, where the approach's fixes
    /// are appended to the route.
    /// </summary>
    private static bool IsApproachRouteFix(AircraftState aircraft, NavigationTarget fix)
    {
        if (aircraft.Phases?.ActiveApproach is not null)
        {
            return true;
        }

        if (aircraft.Approach.PendingClearance is not { ConnectingFix: { } connecting })
        {
            return false;
        }

        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        int index = route.IndexOf(fix);
        return (index >= 0) && (index > route.FindIndex(f => f.Name.Equals(connecting, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// A fix speed the planner plans: the speed (<see cref="PlannedConstraintSpeed"/>), whether a procedure floor gives way to
    /// it, the restriction's type, and whether a controller set it (<see cref="IsControllerSetSpeed"/>).
    /// </summary>
    private readonly record struct FixSpeedPlan(
        double Speed,
        double PublishedKts,
        bool FloorGivesWay,
        CifpSpeedRestrictionType Type,
        bool ControllerSet
    );

    /// <summary>
    /// Plans the fix speed <paramref name="plan"/>, <paramref name="sequencingDistNm"/> before the point the fix sequences,
    /// with no Mach hold in force: the change toward it, faster or slower, starts in its window
    /// (<see cref="SpeedChangeStartsNow"/>), and a speed-up once started runs on to it. Short of the window a speed-up waits at
    /// the present speed while level, pinned as the target so the auto speed schedule does not move it (AIM 5-4-1.a.2(a)
    /// NOTE 2); climbing or descending the schedule flies until the window. A published "at or below" above the present speed
    /// is a maximum only (7110.65 5-7-2), never a speed to fly toward (<see cref="CapTargetAtMaximum"/>). A speed-up to a
    /// controller's crossing speed is an assignment and starts at once.
    /// </summary>
    private static void PlanFixSpeed(AircraftState aircraft, AircraftCategory cat, FixSpeedPlan plan, double sequencingDistNm)
    {
        double constraintSpeed = plan.Speed;
        if (IsMaximumAboveTheSpeed(aircraft, plan))
        {
            HoldReachedPublishedSpeed(aircraft);
            CapTargetAtMaximum(aircraft, constraintSpeed);
            return;
        }

        bool speedUp = constraintSpeed > aircraft.IndicatedAirspeed;
        bool started = speedUp && (aircraft.Targets.TargetSpeed is { } target) && (target >= constraintSpeed - SpeedSnapKts);

        // Within the snap the target is pinned to the constraint, so the schedule does not override it before the fix.
        if ((speedUp && (plan.ControllerSet || started)) || SpeedChangeStartsNow(aircraft, cat, constraintSpeed, sequencingDistNm))
        {
            SetPlannedSpeed(aircraft, constraintSpeed, plan.FloorGivesWay);
            return;
        }

        HoldSpeedOutsideWindow(aircraft, speedUp);
    }

    /// <summary>
    /// Whether <paramref name="plan"/> is a published "at or below" above the present speed, a maximum only (7110.65 5-7-2).
    /// </summary>
    private static bool IsMaximumAboveTheSpeed(AircraftState aircraft, FixSpeedPlan plan) =>
        (plan.Type == CifpSpeedRestrictionType.AtOrBelow) && !plan.ControllerSet && (plan.PublishedKts >= aircraft.IndicatedAirspeed + SpeedSnapKts);

    /// <summary>
    /// Whether <paramref name="restriction"/> is a published "at or below" above the speed the aircraft flies under the Mach
    /// hold, a maximum only (7110.65 5-7-2), never a speed to fly toward: the faster of its present IAS and the Mach's knot
    /// speed is the speed it flies.
    /// </summary>
    private static bool IsMaximumAboveTheMachSpeed(AircraftState aircraft, CifpSpeedRestriction restriction, double mach, bool controllerSet) =>
        (restriction.Type == CifpSpeedRestrictionType.AtOrBelow)
        && !controllerSet
        && (restriction.SpeedKts >= Math.Max(aircraft.IndicatedAirspeed, WindInterpolator.MachToIas(mach, aircraft.Altitude)) + SpeedSnapKts);

    /// <summary>
    /// The speed held short of a fix speed's change window: the present speed while a speed-up waits level (AIM 5-4-1.a.2(a)
    /// NOTE 2), else a published speed the aircraft has reached (<see cref="HoldReachedPublishedSpeed"/>).
    /// </summary>
    private static void HoldSpeedOutsideWindow(AircraftState aircraft, bool speedUp)
    {
        if (speedUp && IsLevelForSpeed(aircraft))
        {
            PinTargetSpeed(aircraft, aircraft.IndicatedAirspeed);
            return;
        }

        HoldReachedPublishedSpeed(aircraft);
    }

    /// <summary>
    /// Holds the last crossed published speed (<see cref="AircraftProcedure.LastCrossedPublishedSpeedKts"/>) once the
    /// aircraft flies it within <see cref="SpeedSnapKts"/>, climbing, level or descending, so the auto speed schedule does
    /// not pull it off until the next restriction needs a change (AIM 5-4-1.a.2(a) NOTE 2). Nothing under an ATC speed or a
    /// Mach hold, in an approach or in a phase that manages speed; every speed ceiling still caps the target in
    /// <see cref="UpdateSpeed"/>. Below 10,000 ft the pin aims at the published speed, UpdateSpeed's 14 CFR 91.117 clamp
    /// holds the aircraft at the limit, and the target held short there keeps the hold once the IAS is outside the snap.
    /// </summary>
    private static void HoldReachedPublishedSpeed(AircraftState aircraft)
    {
        if (
            !aircraft.Targets.HasExplicitSpeedCommand
            && (aircraft.Targets.TargetMach is null)
            && (aircraft.Phases?.ActiveApproach is null)
            && (aircraft.Phases?.CurrentPhase?.ManagesSpeed != true)
            && (aircraft.Procedure.LastCrossedPublishedSpeedKts is { } publishedKts)
            && (Math.Abs(aircraft.IndicatedAirspeed - publishedKts) <= SpeedSnapKts)
        )
        {
            PinTargetSpeed(aircraft, publishedKts);
        }
    }

    /// <summary>Pins the target to <paramref name="kts"/>, never under the speed floor in force.</summary>
    private static void PinTargetSpeed(AircraftState aircraft, double kts) =>
        aircraft.Targets.TargetSpeed = Math.Max(kts, aircraft.Targets.SpeedFloor ?? 0);

    /// <summary>
    /// Whether the aircraft is level: no target altitude, one within <see cref="AltitudeSnapFt"/>, or a top-of-descent
    /// hold (<see cref="ControlTargets.PlannedVerticalRate"/> 0), which holds it level until its top of descent.
    /// </summary>
    private static bool IsLevelForSpeed(AircraftState aircraft) =>
        (aircraft.Targets.TargetAltitude is not { } targetFt)
        || (Math.Abs(targetFt - aircraft.Altitude) <= AltitudeSnapFt)
        || (aircraft.Targets.PlannedVerticalRate == 0);

    /// <summary>Holds a target above the maximum <paramref name="maximumKts"/> down to it; writes nothing otherwise.</summary>
    private static void CapTargetAtMaximum(AircraftState aircraft, double maximumKts)
    {
        if ((aircraft.Targets.TargetSpeed is { } target) && (target > maximumKts))
        {
            aircraft.Targets.TargetSpeed = maximumKts;
        }
    }

    /// <summary>
    /// How much earlier than the change's own time at the type's rate a speed change toward a fix's speed starts.
    /// </summary>
    private const double SpeedChangeWindowMargin = 1.1;

    /// <summary>
    /// Whether the change from the present IAS to <paramref name="targetKts"/>, needed where a fix sequences
    /// <paramref name="sequencingDistNm"/> ahead, starts now: the time to there is within <see cref="SpeedChangeWindowMargin"/>
    /// times the change's time at the type's acceleration or deceleration rate, so the speed is met at the fix rather than
    /// early (AIM 5-4-1.a.2(a) NOTE 2; 7110.65 5-7-1.g NOTE 3). A slowdown judges the time at the present ground speed, as
    /// before; a speed-up at the mean ground speed over the change (the present one plus half the true airspeed it gains at
    /// this altitude), so a large speed-up still crosses at its speed. True within the speed snap or with no ground speed.
    /// The one judge the planner (<see cref="PlanFixSpeed"/>), the at-once fix speeds (<see cref="FixSpeedTargetNow"/>), an
    /// "at or above" floor (<see cref="ApplyMinimumSpeedFloor"/>) and, by its margin, <see cref="PlanCrossingUnderMach"/>
    /// share.
    /// </summary>
    private static bool SpeedChangeStartsNow(AircraftState aircraft, AircraftCategory cat, double targetKts, double sequencingDistNm)
    {
        double deltaKts = targetKts - aircraft.IndicatedAirspeed;
        if ((Math.Abs(deltaKts) < SpeedSnapKts) || (aircraft.GroundSpeed <= 0))
        {
            return true;
        }

        bool speedUp = deltaKts > 0;
        double rate = speedUp ? AircraftPerformance.AccelRate(aircraft.AircraftType, cat) : AircraftPerformance.DecelRate(aircraft.AircraftType, cat);
        double gainedTas =
            WindInterpolator.IasToTas(targetKts, aircraft.Altitude) - WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
        double groundSpeedKts = speedUp ? aircraft.GroundSpeed + (gainedTas / 2.0) : aircraft.GroundSpeed;
        double timeToFixSeconds = sequencingDistNm / (groundSpeedKts / 3600.0);
        return timeToFixSeconds <= (Math.Abs(deltaKts) / rate * SpeedChangeWindowMargin);
    }

    /// <summary>
    /// <see cref="SpeedChangeStartsNow"/> for <paramref name="fix"/>: judged at its sequencing distance along the route, and
    /// at once for a fix no longer on it.
    /// </summary>
    private static bool FixSpeedChangeStartsNow(AircraftState aircraft, NavigationTarget fix, double targetKts)
    {
        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        double cumulativeDistNm = 0;
        for (int i = 0; i < route.Count; i++)
        {
            cumulativeDistNm += GeoMath.DistanceNm((i == 0) ? aircraft.Position : route[i - 1].Position, route[i].Position);
            if (ReferenceEquals(route[i], fix))
            {
                AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
                return SpeedChangeStartsNow(aircraft, cat, targetKts, SequencingDistanceNm(aircraft, route, i, cumulativeDistNm));
            }
        }

        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug("{Callsign}: {Fix} is off the route; its {Speed:F0} kt applies at once", aircraft.Callsign, fix.Name, targetKts);
        }

        return true;
    }

    /// <summary>
    /// Plans a fix's speed (<paramref name="constraintSpeed"/>) under the Mach hold in force, a controller's crossing speed
    /// or a published one under a Mach nobody assigned, <paramref name="sequencingDistNm"/> before the point the fix
    /// sequences: the Mach is held until the window opens,
    /// at the slowdown point for a crossing below the speed it flies (the larger of the IAS and the Mach's IAS
    /// equivalent), and for a crossing at or above it at the earlier of the acceleration point and the point where the
    /// Mach's IAS equivalent reaches the crossing speed. There the Mach hold and SMAX end and the crossing speed is
    /// flown as an IAS (AIM 4-4-12.c). At or below FL240 before the window opens (7110.65 5-7-1.g;
    /// <see cref="MachHandOverAltitudeFt"/>) they end too, handed over to the Mach's own IAS
    /// (<see cref="MachHandOverKts"/>), which the window then slows from as for any IAS. Before either nothing is
    /// written, and the Mach keeps steering the target speed.
    /// </summary>
    private static void PlanCrossingUnderMach(
        AircraftState aircraft,
        AircraftCategory cat,
        double constraintSpeed,
        bool floorGivesWay,
        double sequencingDistNm
    )
    {
        if (aircraft.Targets.TargetMach is not { } mach)
        {
            return;
        }

        double machIas = WindInterpolator.MachToIas(mach, aircraft.Altitude);
        double startSpeed = Math.Max(aircraft.IndicatedAirspeed, machIas);
        double timeToFixSeconds = sequencingDistNm / (aircraft.GroundSpeed / 3600.0);
        bool windowOpen;
        if (constraintSpeed < startSpeed)
        {
            double decelSeconds = (startSpeed - constraintSpeed) / AircraftPerformance.DecelRate(aircraft.AircraftType, cat);
            windowOpen = timeToFixSeconds <= decelSeconds * SpeedChangeWindowMargin;
        }
        else
        {
            double accelSeconds = (constraintSpeed - machIas) / AircraftPerformance.AccelRate(aircraft.AircraftType, cat);
            windowOpen = (machIas >= constraintSpeed - SpeedSnapKts) || (timeToFixSeconds <= accelSeconds * SpeedChangeWindowMargin);
        }

        if (!windowOpen && (aircraft.Altitude > MachHandOverAltitudeFt))
        {
            return;
        }

        // Below FL240 before the window opens the Mach is handed over to its own IAS, which the window then slows from.
        double target = windowOpen ? constraintSpeed : MachHandOverKts(aircraft.AircraftType, mach, aircraft.Altitude);
        LogMachHandOverEnding(aircraft, mach, constraintSpeed, target);
        aircraft.Targets.TargetMach = null;
        aircraft.Targets.SpeedMaxHeld = false;
        if (windowOpen)
        {
            SetPlannedSpeed(aircraft, constraintSpeed, floorGivesWay);
        }
        else
        {
            aircraft.Targets.TargetSpeed = target;
        }
    }

    private static void LogMachHandOverEnding(AircraftState aircraft, double mach, double constraintSpeed, double target)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "{Callsign}: Mach {Mach:F2} ends for the {Speed:F0} kt crossing at {Altitude:F0} ft, targeting {Target:F0} kt",
                aircraft.Callsign,
                mach,
                constraintSpeed,
                aircraft.Altitude,
                target
            );
        }
    }

    /// <summary>
    /// The speed the planner flies to cross a fix's <paramref name="restriction"/>: its published speed under 14 CFR 91.117,
    /// clamped to the speed floor and ceiling in force. With no explicit ATC speed a floor is the procedure's, a minimum
    /// crossed earlier: it holds until the pilot slows for a lower "at" or "at or below" speed ahead, which it then gives
    /// way to (7110.65 5-7-1.g NOTE 3; AIM 5-4-1 NOTE 2), and <c>FloorGivesWay</c> says so. Under an explicit ATC speed,
    /// where only a controller crossing is planned, the floor never gives way: the speed is clamped to it, as
    /// <see cref="ApplyFixSpeedConstraint"/> clamps it at sequencing.
    /// </summary>
    private static (double Speed, bool FloorGivesWay) PlannedConstraintSpeed(
        AircraftState aircraft,
        CifpSpeedRestriction restriction,
        bool speedLimitWaived
    )
    {
        double constraintSpeed = ClampFixSpeedToApproachFloor(aircraft, restriction.SpeedKts);

        // 14 CFR 91.117: cap at 250 KIAS below 10,000 ft MSL
        if (aircraft.Altitude < 10_000 && !speedLimitWaived)
        {
            constraintSpeed = Math.Min(constraintSpeed, 250);
        }

        bool floorGivesWay = false;
        if (aircraft.Targets.SpeedFloor is { } floor)
        {
            floorGivesWay =
                (!aircraft.Targets.HasExplicitSpeedCommand) && (restriction.Type != CifpSpeedRestrictionType.AtOrAbove) && (floor > constraintSpeed);
            if (!floorGivesWay)
            {
                constraintSpeed = Math.Max(constraintSpeed, floor);
            }
        }

        if (aircraft.Targets.SpeedCeiling is { } ceiling)
        {
            constraintSpeed = Math.Min(constraintSpeed, ceiling);
        }

        return (constraintSpeed, floorGivesWay);
    }

    /// <summary>
    /// Targets the planned <paramref name="speed"/>; when a procedure's floor gives way to it
    /// (<see cref="PlannedConstraintSpeed"/>), the floor ends here, as the deceleration for the lower speed starts.
    /// </summary>
    private static void SetPlannedSpeed(AircraftState aircraft, double speed, bool floorGivesWay)
    {
        if (floorGivesWay)
        {
            aircraft.Targets.SpeedFloor = null;
        }

        aircraft.Targets.TargetSpeed = speed;
    }

    /// <summary>
    /// The largest course change, in degrees, flown fly-by at a route fix; a larger one is flown fly-over (a judgement
    /// call: no FAA source sets a limit).
    /// </summary>
    internal const double MaxFlyByCourseChangeDeg = 120.0;

    /// <summary>
    /// The distance before <paramref name="fix"/>, flown from <paramref name="legStart"/>, at which the sequencer starts
    /// the turn, or sequences the fix: for a fly-by fix with <paramref name="nextFix"/> after it the larger of its turn
    /// anticipation and <see cref="NavArrivalNm"/>; for a fly-over or last fix, and for a fix whose course change exceeds
    /// <see cref="MaxFlyByCourseChangeDeg"/>, <see cref="NavArrivalNm"/> alone — except a fix marked
    /// <see cref="NavigationTarget.ForceFlyBy"/>, flown fly-by whatever its course change. Also returns the anticipation
    /// distance (0 alongside <see cref="NavArrivalNm"/>). Under <see cref="TurnModel.Ramp"/> the anticipation includes the
    /// roll-in lead (<see cref="TurnShape.LeadNm"/>).
    /// </summary>
    internal static (double ThresholdNm, double AnticipationNm) SequencingThreshold(
        AircraftState aircraft,
        LatLon legStart,
        NavigationTarget fix,
        NavigationTarget? nextFix,
        TurnModel turnModel
    )
    {
        if ((nextFix is null) || fix.IsFlyOver)
        {
            return (NavArrivalNm, 0);
        }

        double currentLegBearing = GeoMath.BearingTo(legStart, fix.Position);
        double nextLegBearing = GeoMath.BearingTo(fix.Position, nextFix.Position);

        // A change larger than a fly-by turn can take is flown fly-over: reach the fix, then turn. A fix marked
        // ForceFlyBy is exempt: a phase's own lead-in point shapes a turn, not a gate to fly over.
        if ((!fix.ForceFlyBy) && (Math.Abs(NormalizeAngle(nextLegBearing - currentLegBearing)) > MaxFlyByCourseChangeDeg))
        {
            return (NavArrivalNm, 0);
        }

        FlyByTurn turn = FlyByTurnFor(aircraft, currentLegBearing, nextLegBearing, turnModel);

        // Whether the fix is flown as an arc is decided without the roll-in lead: a turn whose bare anticipation is inside
        // NavArrivalNm sequences there as before, and the lead only moves the start of a turn already flown as an arc.
        if (ComputeAnticipationDistanceNm(turn with { LeadNm = 0 }) <= NavArrivalNm)
        {
            return (NavArrivalNm, 0);
        }

        double anticipationNm = ComputeAnticipationDistanceNm(turn);
        return (Math.Max(anticipationNm, NavArrivalNm), anticipationNm);
    }

    /// <summary>
    /// A fly-by turn between two legs: the ground speed and turn rate it is flown at, the two legs' bearings, and the
    /// roll-in lead (<see cref="TurnShape.LeadNm"/>; 0 under <see cref="TurnModel.Instant"/>) its start moves back by.
    /// </summary>
    internal readonly record struct FlyByTurn(
        double GroundSpeedKts,
        double TurnRateDegPerSec,
        double CurrentLegBearing,
        double NextLegBearing,
        double LeadNm
    );

    /// <summary>
    /// The fly-by turn <paramref name="aircraft"/> flies from <paramref name="currentLegBearing"/> onto
    /// <paramref name="nextLegBearing"/>: at its ground speed and its turn rate (the override, else its type's rate), with
    /// the roll-in lead of <paramref name="turnModel"/> that its applied turn rate has still to cover.
    /// </summary>
    internal static FlyByTurn FlyByTurnFor(AircraftState aircraft, double currentLegBearing, double nextLegBearing, TurnModel turnModel)
    {
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        double turnRate = TurnRateFor(aircraft, cat);
        double courseChange = NormalizeAngle(nextLegBearing - currentLegBearing);
        // Only the roll-in still to come: an aircraft already turning into the arc has spent part of its lag.
        double leadNm = TurnShape.LeadNm(TurnLeadInput.Of(aircraft, courseChange, turnRate, cat, turnModel));
        return new FlyByTurn(aircraft.GroundSpeed, turnRate, currentLegBearing, nextLegBearing, leadNm);
    }

    /// <summary>
    /// Computes the turn anticipation distance for a fly-by waypoint.
    /// Based on turn radius (from ground speed and turn rate) and the course change angle.
    /// Returns 0 for negligible turns (&lt;1°), capped at 5nm.
    /// </summary>
    internal static double ComputeAnticipationDistanceNm(
        double groundSpeedKts,
        double turnRateDegPerSec,
        double currentLegBearing,
        double nextLegBearing
    ) => ComputeAnticipationDistanceNm(new FlyByTurn(groundSpeedKts, turnRateDegPerSec, currentLegBearing, nextLegBearing, LeadNm: 0));

    /// <summary>
    /// The anticipation distance of <paramref name="turn"/>: the turn radius times tan(half the course change), plus the
    /// turn's roll-in lead, capped at 5 nm; 0 for a negligible turn (&lt;1°).
    /// </summary>
    internal static double ComputeAnticipationDistanceNm(FlyByTurn turn)
    {
        double courseChange = Math.Abs(NormalizeAngle(turn.NextLegBearing - turn.CurrentLegBearing));
        if (courseChange < 1.0)
        {
            return 0;
        }

        // Turn radius: R = GS / (turnRate × 2π) in nm (GS in nm/hr, turnRate in deg/s → rad/s)
        double turnRateRadPerSec = turn.TurnRateDegPerSec * Math.PI / 180.0;
        double gsNmPerSec = turn.GroundSpeedKts / 3600.0;
        double radiusNm = gsNmPerSec / turnRateRadPerSec;

        double halfAngleRad = courseChange * Math.PI / 360.0;
        double anticipation = (radiusNm * Math.Tan(halfAngleRad)) + turn.LeadNm;

        return Math.Min(anticipation, 5.0);
    }

    /// <summary>
    /// Computes an arc-blended heading for smooth fly-by turns.
    /// Finds the inscribed turn circle tangent to both legs and returns the tangent heading.
    /// </summary>
    internal static double ComputeArcBlendedHeading(
        LatLon aircraftPos,
        double groundSpeedKts,
        double turnRateDegPerSec,
        LatLon waypointPos,
        double currentLegBearing,
        double nextLegBearing
    ) =>
        ComputeArcBlendedHeading(
            aircraftPos,
            waypointPos,
            new FlyByTurn(groundSpeedKts, turnRateDegPerSec, currentLegBearing, nextLegBearing, LeadNm: 0)
        );

    /// <summary>
    /// The arc-blended heading of <paramref name="turn"/> at <paramref name="aircraftPos"/>: the tangent heading of the
    /// circle inscribed between the legs. A roll-in lead widens the circle to R + lead / tan(half the course change), so
    /// its tangent points move back along the legs by the lead, matching <see cref="ComputeAnticipationDistanceNm(FlyByTurn)"/>.
    /// </summary>
    internal static double ComputeArcBlendedHeading(LatLon aircraftPos, LatLon waypointPos, FlyByTurn turn)
    {
        double currentLegBearing = turn.CurrentLegBearing;
        double courseChange = NormalizeAngle(turn.NextLegBearing - currentLegBearing);
        if (Math.Abs(courseChange) < 1.0)
        {
            return GeoMath.BearingTo(aircraftPos, waypointPos);
        }

        // Turn radius, widened by the roll-in lead
        double turnRateRadPerSec = turn.TurnRateDegPerSec * Math.PI / 180.0;
        double gsNmPerSec = turn.GroundSpeedKts / 3600.0;
        double halfAngleRad = Math.Abs(courseChange) * Math.PI / 360.0;
        double radiusNm = gsNmPerSec / turnRateRadPerSec;
        if (turn.LeadNm > 0)
        {
            radiusNm += turn.LeadNm / Math.Tan(halfAngleRad);
        }

        // Turn center: offset perpendicular to the bisector of the two legs
        bool turnRight = courseChange > 0;
        double bisector = NormalizeBearing(currentLegBearing + courseChange / 2.0);
        double perpBearing = turnRight ? bisector + 90.0 : bisector - 90.0;
        perpBearing = NormalizeBearing(perpBearing);

        // Offset distance from waypoint to turn center
        double cosHalf = Math.Cos(halfAngleRad);
        double offsetNm = cosHalf > 0.01 ? radiusNm / cosHalf : radiusNm;

        LatLon center = GeoMath.ProjectPointRaw(waypointPos, perpBearing, offsetNm);

        // Aircraft's bearing from turn center
        double radialFromCenter = GeoMath.BearingTo(center, aircraftPos);

        // Tangent heading = perpendicular to radial, in turn direction
        double tangent = turnRight ? radialFromCenter + 90.0 : radialFromCenter - 90.0;
        return NormalizeBearing(tangent);
    }

    /// <summary>
    /// Clamps a fix/restriction-derived target speed to a flyable minimum — the aircraft's
    /// final-approach speed (FAS). No published speed restriction may legitimately require an
    /// aircraft to fly below the speed it would hold on short final, so a corrupt CIFP value
    /// (e.g. a continuation-record padding artifact parsed as 2 kt) cannot near-stop the
    /// aircraft in flight. Logs a warning so the underlying data problem stays visible.
    /// </summary>
    private static double ClampFixSpeedToApproachFloor(AircraftState aircraft, double restrictionKts)
    {
        double fas = AircraftPerformance.ApproachSpeed(aircraft.AircraftType, AircraftCategorization.Categorize(aircraft.AircraftType));
        if (restrictionKts >= fas)
        {
            return restrictionKts;
        }

        Log.LogWarning(
            "[Speed] {Callsign}: fix speed restriction {Restr:F0}kt is below final-approach speed {Fas:F0}kt — clamping (check CIFP data)",
            aircraft.Callsign,
            restrictionKts,
            fas
        );
        return fas;
    }

    /// <summary>
    /// Applies altitude and speed constraints from a navigation target when via mode is active.
    /// SID via mode enforces climb restrictions; STAR via mode enforces descent restrictions.
    /// </summary>
    internal static void ApplyFixConstraints(AircraftState aircraft, NavigationTarget target) =>
        ApplyFixConstraints(aircraft, target, slowdownLeftToPlanner: false);

    /// <summary>
    /// As <see cref="ApplyFixConstraints(AircraftState, NavigationTarget)"/>, for the first constrained fix when a climb via
    /// or descend via is issued: the slowdown for a lower speed there is left to the planner's deceleration timing rather
    /// than started at once (7110.65 5-7-1.g NOTE 3; AIM 5-4-1.a.2(a) NOTE 2). A higher speed or an "at or above" minimum
    /// above the present speed waits for its acceleration window (<see cref="SpeedChangeStartsNow"/>), and the speed is still
    /// remembered as the last published one.
    /// </summary>
    internal static void ApplyViaClearanceFixConstraints(AircraftState aircraft, NavigationTarget target) =>
        ApplyFixConstraints(aircraft, target, slowdownLeftToPlanner: true);

    /// <summary>
    /// As <see cref="ApplyFixConstraints(AircraftState, NavigationTarget)"/>, for the fix the aircraft has just sequenced
    /// onto: a speed below the present one is left to the speed planner's deceleration window, in every mode, a
    /// controller-set speed under an assigned speed too, so the aircraft holds its speed until the slowdown point
    /// (7110.65 5-7-1.g NOTE 3; AIM 5-4-1.a.2(a) NOTE 2), and under a Mach hold a controller-set speed too, which the
    /// planner plans there (<see cref="PlanCrossingUnderMach"/>). Under an ATC-assigned Mach a published speed is not
    /// applied at all (an assigned speed outranks it, AIM 5-4-1.a.1); under a Mach nobody assigned the planner plans the
    /// published speeds too (<see cref="PlanCrossingUnderMach"/>), so the sequencing leaves a lower one to it, and a
    /// published maximum above the speed the Mach flies is not applied at all. An altitude is left immediate by the flag
    /// itself; an acceleration and an "at or above" floor above the present speed wait for their acceleration window
    /// (<see cref="SpeedChangeStartsNow"/>) whatever the flag.
    /// </summary>
    internal static void ApplySequencedFixConstraints(AircraftState aircraft, NavigationTarget target) =>
        ApplyFixConstraints(aircraft, target, slowdownLeftToPlanner: (aircraft.Targets.TargetMach is null) || IsControllerSetSpeed(target));

    private static void ApplyFixConstraints(AircraftState aircraft, NavigationTarget target, bool slowdownLeftToPlanner)
    {
        bool sidVia = aircraft.Procedure.SidViaMode;
        bool starVia = aircraft.Procedure.StarViaMode;
        bool hasConstraint = target.AltitudeRestriction is not null || target.SpeedRestriction is not null;

        if (!sidVia && !starVia && !hasConstraint)
        {
            return;
        }

        // Under a climb via the target is its top altitude under the ceilings ahead: an at-or-above restriction never is.
        bool climbVia = ApplyClimbViaAltitude(aircraft);
        if ((!climbVia) && (target.AltitudeRestriction is { } alt) && AltitudeRestrictionInForce.IsInForce(aircraft, alt))
        {
            ApplyFixAltitudeConstraint(aircraft, target, alt);
        }

        ApplyFixSpeedConstraint(aircraft, target, slowdownLeftToPlanner);
    }

    /// <summary>
    /// Targets the speed on the first route fix that has one when reaching it means speeding up: a speed above the
    /// present one, or an "at or above" minimum, which becomes the floor. Either waits for its acceleration window
    /// (<see cref="SpeedChangeStartsNow"/>), which the planner then opens. A lower speed is left to the planner's
    /// deceleration timing, so the aircraft keeps its present speed until it has to slow (7110.65 5-7-1.g NOTE 3;
    /// AIM 4-4-12.f.3 NOTE). Nothing while the published speeds are deleted or an ATC speed is assigned.
    /// </summary>
    internal static void ApplyNextPublishedSpeed(AircraftState aircraft)
    {
        if (
            (aircraft.Targets.NavigationRoute.Find(f => f.SpeedRestriction is not null) is { SpeedRestriction: { } spd } next)
            && ((spd.Type == CifpSpeedRestrictionType.AtOrAbove) || ((spd.SpeedKts > aircraft.IndicatedAirspeed) && !IsCeilingOnly(aircraft, next)))
        )
        {
            ApplyFixSpeedConstraint(aircraft, next, slowdownLeftToPlanner: false);
        }
    }

    /// <summary>
    /// Whether a controller set <paramref name="fix"/>'s speed restriction (a CFIX carrying a speed, a constrained
    /// direct-to's speed constraint or a "DVIA SPD n FIX"), which stamps the fix's speed with its transmission or leaves a
    /// speed revert on it, rather than the procedure publishing it. An altitude-only crossing leaves the speed the
    /// procedure's.
    /// </summary>
    internal static bool IsControllerSetSpeed(NavigationTarget fix) =>
        (fix.SpeedTransmissionId is not null)
        || Commands.NavigationCommandHandler.HasPlainRevert(fix)
        || (fix.RevertMach is not null)
        || fix.RevertSpeedMax
        || ((fix.RevertResume is { } resume) && (resume != SpeedResumeKind.ExceptSpeed));

    /// <summary>
    /// Whether <paramref name="fix"/>'s speed restriction binds under the given speed state: it has one, the published
    /// speeds are not deleted, and no ATC speed is in force unless the controller set the fix's speed itself. The rule
    /// <see cref="ApplyFixSpeedConstraint"/> flies and the nav-route overlay shows for published speeds
    /// (<see cref="NavRouteSpeedLatency"/>). The overlay never draws a controller-set speed latent, while under DSR this
    /// rule keeps the physics from flying a controller crossing speed (YAAT-1920).
    /// </summary>
    /// <param name="fix">The route fix whose speed is judged.</param>
    /// <param name="explicitSpeedInForce">Whether an ATC speed is in force (<see cref="ControlTargets.HasExplicitSpeedCommand"/>).</param>
    /// <param name="speedRestrictionsDeleted">Whether DSR is in force (<see cref="AircraftProcedure.SpeedRestrictionsDeleted"/>).</param>
    /// <returns>True when the fix's speed applies.</returns>
    internal static bool PublishedSpeedApplies(NavigationTarget fix, bool explicitSpeedInForce, bool speedRestrictionsDeleted) =>
        (fix.SpeedRestriction is not null) && !speedRestrictionsDeleted && !(explicitSpeedInForce && !IsControllerSetSpeed(fix));

    /// <summary>
    /// Applies <paramref name="target"/>'s speed restriction: an "at or above" minimum as the floor, any other as the
    /// target speed and the last published speed. With <paramref name="slowdownLeftToPlanner"/>, a target below the
    /// present speed is left to <see cref="UpdateSpeedPlanning"/>, though still remembered as the last published speed.
    /// </summary>
    private static void ApplyFixSpeedConstraint(AircraftState aircraft, NavigationTarget target, bool slowdownLeftToPlanner)
    {
        // An ATC-assigned speed outranks a published one until ATC ends it (7110.65 5-7-1.c, 5-7-4; AIM 4-4-12.f), the
        // same rule UpdateSpeedPlanning and the speed stamp (SpeedTransmissionId) keep. A crossing speed a controller set is itself an ATC
        // assignment, issued after the speed in force, and still applies.
        if (
            PublishedSpeedApplies(target, aircraft.Targets.HasExplicitSpeedCommand, aircraft.Procedure.SpeedRestrictionsDeleted)
            && (target.SpeedRestriction is { } spd)
        )
        {
            if (spd.Type == CifpSpeedRestrictionType.AtOrAbove)
            {
                ApplyMinimumSpeedFloor(aircraft, target, spd.SpeedKts);
            }
            else
            {
                ApplyFixTargetSpeed(aircraft, target, spd.SpeedKts, slowdownLeftToPlanner);
            }
        }
    }

    /// <summary>
    /// An "at or above" minimum <paramref name="minimumKts"/> on <paramref name="target"/>: the floor (the 91.117 cap is
    /// enforced against it in UpdateSpeed), never a pull down toward the minimum and never a terminating ceiling memory.
    /// Below the minimum and short of its acceleration window (<see cref="FixSpeedChangeStartsNow"/>) a published floor waits:
    /// the planner speeds up to it in its window, and crossing the fix sets it. A controller's minimum is set at once.
    /// </summary>
    private static void ApplyMinimumSpeedFloor(AircraftState aircraft, NavigationTarget target, double minimumKts)
    {
        if (
            (aircraft.IndicatedAirspeed >= minimumKts - SpeedSnapKts)
            || IsControllerSetSpeed(target)
            || FixSpeedChangeStartsNow(aircraft, target, minimumKts)
        )
        {
            aircraft.Targets.SpeedFloor = aircraft.Targets.SpeedFloor is { } existingFloor ? Math.Max(existingFloor, minimumKts) : minimumKts;
        }
    }

    /// <summary>
    /// An "at" or "at or below" speed <paramref name="fixKts"/> on <paramref name="target"/>: capped at 250 below 10,000 ft
    /// and clamped to the floor and ceiling in force, targeted when <see cref="FixSpeedTargetNow"/> says so, and remembered as
    /// the last published speed.
    /// </summary>
    private static void ApplyFixTargetSpeed(AircraftState aircraft, NavigationTarget target, double fixKts, bool slowdownLeftToPlanner)
    {
        double targetSpeed = ClampFixSpeedToApproachFloor(aircraft, fixKts);

        // 14 CFR 91.117: cap speed restrictions at 250 KIAS below 10,000 ft MSL.
        if (!aircraft.IsOnGround && (aircraft.Altitude < 10_000))
        {
            targetSpeed = Math.Min(targetSpeed, 250);
        }

        // Clamp via-mode speed to active floor/ceiling
        targetSpeed = Math.Min(Math.Max(targetSpeed, aircraft.Targets.SpeedFloor ?? 0), aircraft.Targets.SpeedCeiling ?? double.MaxValue);

        if (FixSpeedTargetNow(aircraft, target, targetSpeed, slowdownLeftToPlanner) is { } now)
        {
            aircraft.Targets.TargetSpeed = now;
        }

        // AIM 5-4-1 NOTE 2: remember the last published speed so that if the
        // procedure terminates without further ATC instruction the aircraft
        // does not accelerate beyond it. Under a via clearance a crossing speed
        // the controller set ends at its fix (7110.65 5-7-2.e), so it is not one.
        if (!(aircraft.Procedure.ProcedureSpeedsInForce && IsControllerSetSpeed(target)))
        {
            aircraft.Procedure.LastProcedureSpeedKts = targetSpeed;
        }
    }

    /// <summary>
    /// The target <see cref="ApplyFixSpeedConstraint"/> sets at once for <paramref name="fix"/>'s speed
    /// <paramref name="fixSpeed"/>, or null to set none: a slowdown unless it is left to the planner; above the airspeed, the
    /// fix speed once its acceleration window is open (<see cref="FixSpeedChangeStartsNow"/>; before it the planner speeds up
    /// in the window), or for a ceiling only (<see cref="IsCeilingOnly"/>) the lower of the present target and the ceiling,
    /// which pulls a higher target down at once and never pulls the aircraft up to it. A published "at or below" above the
    /// airspeed is a maximum only (7110.65 5-7-2): it pulls a higher target down to it and otherwise sets nothing.
    /// </summary>
    private static double? FixSpeedTargetNow(AircraftState aircraft, NavigationTarget fix, double fixSpeed, bool slowdownLeftToPlanner)
    {
        if (fixSpeed <= aircraft.IndicatedAirspeed)
        {
            return slowdownLeftToPlanner ? null : fixSpeed;
        }

        if (IsCeilingOnly(aircraft, fix))
        {
            return Math.Min(aircraft.Targets.TargetSpeed ?? aircraft.IndicatedAirspeed, fixSpeed);
        }

        if (
            (fix.SpeedRestriction is { Type: CifpSpeedRestrictionType.AtOrBelow } maximum)
            && (maximum.SpeedKts > aircraft.IndicatedAirspeed)
            && !IsControllerSetSpeed(fix)
        )
        {
            return ((aircraft.Targets.TargetSpeed is { } target) && (target > fixSpeed)) ? fixSpeed : null;
        }

        return (IsControllerSetSpeed(fix) || FixSpeedChangeStartsNow(aircraft, fix, fixSpeed)) ? fixSpeed : null;
    }

    /// <summary>
    /// Targets the altitude <paramref name="target"/>'s in-force restriction <paramref name="alt"/> calls for. A climb takes
    /// its target from the climb scan (<see cref="PlanClimbScan"/>) over the route from <paramref name="target"/> (or over
    /// that fix alone when it is not on the route), so a fix never raises the target above the cleared or top altitude nor
    /// above a later ceiling; it is left alone when that is not above the present altitude. A descent off a via, met bound
    /// or not, takes its target from the descent scan (<see cref="ApplyDescendingFixBound"/>), so a floor ahead still holds it.
    /// </summary>
    private static void ApplyFixAltitudeConstraint(AircraftState aircraft, NavigationTarget target, CifpAltitudeRestriction alt)
    {
        if (ClimbsToFixBound(aircraft, alt))
        {
            ApplyClimbScanAtFix(aircraft, target);
            return;
        }

        if ((ClearedAltitudeMeetingBound(aircraft, alt) is { } cleared) && (!DescendsToClearedOffVia(aircraft, cleared)))
        {
            // The bound does not move the aircraft: it keeps flying to its cleared altitude
            if (Math.Abs(cleared - aircraft.Altitude) > AltitudeSnapFt)
            {
                aircraft.Targets.TargetAltitude = cleared;
            }

            return;
        }

        ApplyDescendingFixBound(aircraft, target, alt);
    }

    /// <summary>
    /// Whether the aircraft descends to its <paramref name="cleared"/> altitude off a descend via and a SID, so a bound that
    /// altitude meets is judged by the descent scan (<see cref="PlanDescentScan"/>) with the floors ahead.
    /// </summary>
    private static bool DescendsToClearedOffVia(AircraftState aircraft, double cleared) =>
        (!aircraft.Procedure.StarViaMode) && (!aircraft.Procedure.SidViaMode) && (cleared < aircraft.Altitude - AltitudeSnapFt);

    /// <summary>
    /// Targets the altitude a fix that does not mean a climb (<see cref="ClimbsToFixBound"/>) calls for. Off a descend via
    /// and a SID it is the descent scan's (<see cref="PlanDescentScan"/>) over the route from <paramref name="target"/> (or
    /// over that fix alone when it is not on the route), so no ceiling takes the target below a floor ahead; it is left alone
    /// when that is not below the present altitude. Under a via it is what <paramref name="alt"/> resolves to
    /// (<see cref="ApplyViaDescendingFixBound"/>).
    /// </summary>
    private static void ApplyDescendingFixBound(AircraftState aircraft, NavigationTarget target, CifpAltitudeRestriction alt)
    {
        if ((aircraft.Procedure.StarViaMode) || (aircraft.Procedure.SidViaMode))
        {
            ApplyViaDescendingFixBound(aircraft, alt);
            return;
        }

        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        int start = route.IndexOf(target);
        List<NavigationTarget> scanned = (start >= 0) ? route : [target];
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        if ((PlanDescentScan(aircraft, cat, scanned, Math.Max(start, 0)).TargetFt is { } descendTo) && (descendTo < aircraft.Altitude))
        {
            aircraft.Targets.TargetAltitude = descendTo;
        }
    }

    /// <summary>
    /// Targets what <paramref name="alt"/> resolves to for a fix that does not mean a climb under a descend via or a SID:
    /// under a descend via the depicted altitude, never below the via's floor.
    /// </summary>
    private static void ApplyViaDescendingFixBound(AircraftState aircraft, CifpAltitudeRestriction alt)
    {
        bool starVia = aircraft.Procedure.StarViaMode;

        // A descend via flies down to the depicted altitudes; on a SID the restriction resolves as a climb's
        double? resolvedAlt = ResolveAltitudeRestriction(aircraft, alt, isDescending: starVia);
        if (resolvedAlt is { } targetAlt)
        {
            // Apply the STAR floor limit (only in via mode)
            if ((starVia) && (aircraft.Procedure.StarViaFloor is { } floor))
            {
                targetAlt = Math.Max(targetAlt, floor);
            }

            aircraft.Targets.TargetAltitude = targetAlt;
        }
    }

    /// <summary>
    /// Whether <paramref name="alt"/> at the fix ahead means a climb: off a descend via, never for a bound that resolves
    /// below the aircraft (an at or an at-or-below under it, which takes the descending path, SID via included), toward a
    /// cleared altitude above the present one that already meets the bound, else (with the bound not met) under a SID via
    /// or from at or below the bound's value.
    /// </summary>
    private static bool ClimbsToFixBound(AircraftState aircraft, CifpAltitudeRestriction alt)
    {
        if (aircraft.Procedure.StarViaMode)
        {
            return false;
        }

        if ((ResolveAltitudeRestriction(aircraft, alt, isDescending: false) is { } resolved) && (resolved < aircraft.Altitude - AltitudeSnapFt))
        {
            return false;
        }

        if (ClearedAltitudeMeetingBound(aircraft, alt) is { } cleared)
        {
            return cleared > aircraft.Altitude + AltitudeSnapFt;
        }

        return (aircraft.Procedure.SidViaMode) || (aircraft.Altitude <= alt.Altitude1Ft);
    }

    /// <summary>
    /// Targets the climb scan's altitude (<see cref="PlanClimbScan"/>) over the route from <paramref name="target"/>, or over
    /// that fix alone when it is not on the route, when that is above the present altitude.
    /// </summary>
    private static void ApplyClimbScanAtFix(AircraftState aircraft, NavigationTarget target)
    {
        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        int start = route.IndexOf(target);
        List<NavigationTarget> scanned = (start >= 0) ? route : [target];
        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        if ((PlanClimbScan(aircraft, cat, scanned, Math.Max(start, 0)).TargetFt is { } climbTo) && (climbTo > aircraft.Altitude))
        {
            aircraft.Targets.TargetAltitude = climbTo;
        }
    }

    /// <summary>
    /// The cleared altitude (<see cref="NavigationCommandHandler.ClearedAltitude"/>) when it already meets
    /// <paramref name="restriction"/>'s bound outside a descend or climb via
    /// (<see cref="NavigationCommandHandler.CrossingBoundMetByClearance"/>); otherwise null, and the restriction resolves as
    /// <see cref="ResolveAltitudeRestriction"/> says. A via clearance flies to the depicted altitudes and clears the
    /// assigned altitude, so it never meets a bound this way; nor does an in-force published approach floor below the cleared
    /// altitude, which the aircraft descends to once established on the approach (AIM 5-4-7.f; 7110.65 4-8-1.a.4).
    /// </summary>
    private static double? ClearedAltitudeMeetingBound(AircraftState aircraft, CifpAltitudeRestriction restriction) =>
        NavigationCommandHandler.CrossingBoundMetByClearance(aircraft, restriction) ? NavigationCommandHandler.ClearedAltitude(aircraft) : null;

    /// <summary>
    /// How far <paramref name="altitude"/> still is from the side of <paramref name="restriction"/>'s bound it is flying to:
    /// a descent's ceiling (at-or-below, a window's top), a climb's floor (at-or-above, a window's bottom). Zero or less once
    /// on the right side, or when the restriction has no bound that way.
    /// </summary>
    private static double FeetShortOfBound(double altitude, CifpAltitudeRestriction restriction, bool descending)
    {
        double? bound = (descending, restriction.Type) switch
        {
            (true, CifpAltitudeRestrictionType.AtOrBelow or CifpAltitudeRestrictionType.Between) => restriction.Altitude1Ft,
            (false, CifpAltitudeRestrictionType.AtOrAbove) => restriction.Altitude1Ft,
            (false, CifpAltitudeRestrictionType.Between) => restriction.Altitude2Ft,
            _ => null,
        };
        if (bound is not { } b)
        {
            return 0;
        }

        return descending ? altitude - b : b - altitude;
    }

    /// <summary>
    /// The along-route distance from the aircraft to where it sequences <paramref name="route"/>[<paramref name="i"/>]:
    /// <paramref name="cumulativeDistNm"/> (the distance to the fix itself) less the fix's
    /// <see cref="SequencingThreshold"/>, never below zero. A crossing restriction holds where the fix sequences, so the
    /// planners aim their required rate here (AIM 1-2-1.b.1, 4-4-10.e). For a fly-by turn under 90° the threshold is the
    /// turn anticipation, so this measures to the turn start, which is at or before sequencing. The planners measure it
    /// without the ramp's roll-in lead (at most a few tenths of a mile), which they run without the session's turn model.
    /// </summary>
    internal static double SequencingDistanceNm(AircraftState aircraft, List<NavigationTarget> route, int i, double cumulativeDistNm)
    {
        LatLon legStart = (i == 0) ? aircraft.Position : route[i - 1].Position;
        NavigationTarget? nextFix = (i + 1 < route.Count) ? route[i + 1] : null;
        return Math.Max(0, cumulativeDistNm - SequencingThreshold(aircraft, legStart, route[i], nextFix, TurnModel.Instant).ThresholdNm);
    }

    /// <summary>
    /// The vertical rate that covers <paramref name="feetToBound"/> in <paramref name="distanceNm"/>, between
    /// <paramref name="floorRateFpm"/> (the standard rate for a climb, <see cref="PlannedDescentFloorRate"/> for a descent; never
    /// above the maximum) and <paramref name="maxRateFpm"/> (twice the standard rate for a climb,
    /// <see cref="PlannedDescentMaxRate"/> for a descent); the maximum when the sequencing point is less than six seconds away.
    /// </summary>
    private static double BoundCrossingRate(double feetToBound, double distanceNm, double groundSpeedKts, double floorRateFpm, double maxRateFpm)
    {
        double timeMinutes = distanceNm / (groundSpeedKts / 60.0);
        return (timeMinutes > 0.1) ? Math.Clamp(feetToBound / timeMinutes, Math.Min(floorRateFpm, maxRateFpm), maxRateFpm) : maxRateFpm;
    }

    /// <summary>
    /// The least a descent planner flies toward a bound it has time for: <paramref name="standardRate"/>, no steeper than the
    /// normal descent angle (<see cref="DescentAngleCapFpm"/>); the max angle is only for catching up.
    /// </summary>
    private static double PlannedDescentFloorRate(AircraftState aircraft, AircraftCategory cat, double standardRate) =>
        Math.Min(standardRate, DescentAngleCapFpm(aircraft, cat, maxAngle: false));

    /// <summary>
    /// The most a descent planner (top of descent, the descent scan, a crossing's bound) may descend at: twice
    /// <paramref name="standardRate"/>, no steeper than the maximum descent angle (<see cref="DescentAngleCapFpm"/>).
    /// </summary>
    private static double PlannedDescentMaxRate(AircraftState aircraft, AircraftCategory cat, double standardRate) =>
        Math.Min(standardRate * 2.0, DescentAngleCapFpm(aircraft, cat, maxAngle: true));

    /// <summary>
    /// The descent rate (fpm) that flies a flight-path angle measured on true airspeed at every altitude: tan(angle) x TAS x
    /// <see cref="FpmPerKt"/>, TAS from <see cref="WindInterpolator.IasToTas"/>. The angles are the owner's table (an aviation
    /// consult's judgement values): jet 4 deg normal / 6 deg max, turboprop 5 / 7, piston 4 / 6; helicopters are exempt
    /// (<see cref="double.MaxValue"/>). The normal-angle rate never goes below <see cref="NormalDescentCapFloorFpm"/>. The
    /// normal angle caps every profile-rate descent but the final approach and landing phases' (<see cref="BaseVerticalRate"/>)
    /// and floors a planner's bound crossing (<see cref="PlannedDescentFloorRate"/>); the max angle caps the planners'
    /// catch-up rates (<see cref="PlannedDescentMaxRate"/>). Expedite and phase-commanded rates are never capped.
    /// </summary>
    private static double DescentAngleCapFpm(AircraftState aircraft, AircraftCategory cat, bool maxAngle)
    {
        if (cat == AircraftCategory.Helicopter)
        {
            return double.MaxValue;
        }

        (double normalDeg, double maxDeg) = cat switch
        {
            AircraftCategory.Turboprop => (5.0, 7.0),
            AircraftCategory.Jet or AircraftCategory.Piston => (4.0, 6.0),
            _ => throw new UnreachableException($"no descent angles for {cat}"),
        };

        double tasKts = WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
        double rateFpm = Math.Tan((maxAngle ? maxDeg : normalDeg) * DegToRad) * tasKts * FpmPerKt;
        return maxAngle ? rateFpm : Math.Max(rateFpm, NormalDescentCapFloorFpm);
    }

    /// <summary>
    /// Resolves an altitude restriction to a concrete target altitude based on the aircraft's
    /// current altitude and the restriction type (At, AtOrAbove, AtOrBelow, Between).
    /// Returns null if the aircraft already satisfies the restriction.
    /// When <paramref name="isDescending"/> is true (a descend via, or a non-via aircraft above the bound), AtOrAbove
    /// constraints resolve to the depicted altitude even when the aircraft is above it: the pilot descends TO the constraint
    /// altitude. When false, AtOrBelow constraints resolve to the depicted altitude even when below it; that value is a cap,
    /// and the climb scan (<see cref="PlanClimbScan"/>) never climbs past the cleared or top altitude for it.
    /// </summary>
    private static double? ResolveAltitudeRestriction(AircraftState aircraft, CifpAltitudeRestriction alt, bool isDescending)
    {
        return alt.Type switch
        {
            CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.GlideSlopeIntercept => alt.Altitude1Ft,
            CifpAltitudeRestrictionType.AtOrAbove => (isDescending || aircraft.Altitude < alt.Altitude1Ft) ? alt.Altitude1Ft : null,
            CifpAltitudeRestrictionType.AtOrBelow => (!isDescending || aircraft.Altitude > alt.Altitude1Ft) ? alt.Altitude1Ft : null,
            CifpAltitudeRestrictionType.Between => ResolveBetweenRestriction(aircraft, alt, isDescending),
            _ => null,
        };
    }

    private static double? ResolveBetweenRestriction(AircraftState aircraft, CifpAltitudeRestriction alt, bool isDescending)
    {
        if (alt.Altitude2Ft is not { } lower)
        {
            return null;
        }

        // Descent (STAR via): always target the lower bound — the upper bound is permissiveness
        if (isDescending)
        {
            return aircraft.Altitude > lower ? lower : null;
        }

        // Climb (SID via): always target the upper bound — pilots want to get high fast
        return aircraft.Altitude < alt.Altitude1Ft ? alt.Altitude1Ft : null;
    }

    /// <summary>
    /// The altitude a climb via flies to now (7110.65 4-5-7.h.10 NOTEs; AIM 5-2-9 Examples 6-7): its top altitude
    /// (<see cref="AircraftProcedure.ClimbViaTargetFt"/>), lowered by the lowest ceiling on a route fix still ahead — an
    /// at, an at-or-below, or the upper bound of a between restriction. An at-or-above restriction is never the target:
    /// the climb to the top altitude meets it. An aircraft already above a ceiling ahead holds its altitude, since a via
    /// clearance never commands a descent. Null when no climb via is in force.
    /// </summary>
    internal static double? ClimbViaAltitude(AircraftState aircraft)
    {
        if (aircraft.Procedure.ClimbViaTargetFt is not { } top)
        {
            return null;
        }

        double target = top;
        foreach (NavigationTarget fix in aircraft.Targets.NavigationRoute)
        {
            if (
                (fix.AltitudeRestriction is { } restriction)
                && (
                    restriction.Type is CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.AtOrBelow or CifpAltitudeRestrictionType.Between
                )
                && AltitudeRestrictionInForce.IsInForce(aircraft, restriction)
            )
            {
                target = Math.Min(target, restriction.Altitude1Ft);
            }
        }

        return Math.Max(target, Math.Min(top, aircraft.Altitude));
    }

    /// <summary>
    /// Under a climb via, targets <see cref="ClimbViaAltitude"/> and returns true; while
    /// <see cref="Phases.Tower.DepartureProcedurePhase"/> flies its coded legs it caps each leg itself, so the target is
    /// left to it. Reaching the top clears the climb via, keeping the top as the assigned altitude. False when no climb via
    /// is in force.
    /// </summary>
    private static bool ApplyClimbViaAltitude(AircraftState aircraft)
    {
        if (ClimbViaAltitude(aircraft) is not { } climbVia)
        {
            return false;
        }

        if (aircraft.Phases?.CurrentPhase is not Phases.Tower.DepartureProcedurePhase)
        {
            aircraft.Targets.TargetAltitude = climbVia;
        }

        // Reaching the top with nothing left to fly ends the climb via, keeping the top target so the aircraft levels there
        // (7110.65 4-5-7.h.10; AIM 5-2-9.h.8). While the SID's coded legs fly the aircraft they hold their own route off the
        // live one and keep the interim CTO altitude behind the via, so the top is theirs to hold until they hand over.
        bool legsOwnAltitude = aircraft.Phases?.CurrentPhase is not Phases.Tower.DepartureProcedurePhase;
        if (legsOwnAltitude && !aircraft.Targets.HasRouteToFly && (Math.Abs(aircraft.Altitude - climbVia) <= ClimbViaTopReachedToleranceFt))
        {
            aircraft.Procedure.ClimbViaTargetFt = null;
            aircraft.Procedure.ClimbViaTransmissionId = null;
            aircraft.Procedure.SidViaMode = false;
            aircraft.Procedure.ClimbViaTopFromTdls = false;
            aircraft.Procedure.SidViaCeiling = null;
            aircraft.Procedure.ActiveSidId = null;
            aircraft.Procedure.DepartureRunway = null;
            // The top is where the aircraft stays: the assigned altitude keeps it there for anything that rebuilds the
            // target from it after the via is gone.
            aircraft.Targets.AssignedAltitude = climbVia;
        }

        return true;
    }

    /// <summary>
    /// Whether a climb via is still in force below its top altitude: the route ending does not end it, since the top may lie
    /// above a ceiling on the route's last fix.
    /// </summary>
    private static bool ClimbViaInForceBelowTop(AircraftState aircraft) =>
        (aircraft.Procedure.ClimbViaTargetFt is { } top) && (aircraft.Altitude < top - ClimbViaTopReachedToleranceFt);

    /// <summary>
    /// Remembers the "at" or "at or below" speed published on a procedure fix the aircraft just crossed, whatever speed
    /// it was flying, so a later "resume normal speed" or "resume published speed" holds it as the ceiling until the next
    /// published speed restriction (AIM 5-4-1 NOTE 2). The caller passes only a published speed, never one a controller
    /// set (<see cref="IsControllerSetSpeed"/>). An "at or above" speed is a minimum, never a ceiling, and leaves the
    /// memory as it was. A DVXM's named fix (<paramref name="sequenced"/> holding the
    /// <see cref="SpeedResumeKind.ExceptSpeed"/> end) records nothing: its own published speed was replaced by the assigned one,
    /// and the end has just cleared the memory, so past it only the next published speed beyond governs.
    /// </summary>
    private static void RecordCrossedPublishedSpeed(AircraftState aircraft, CifpSpeedRestriction? published, NavigationTarget sequenced)
    {
        if (
            (published is not { } crossed)
            || (crossed.Type == CifpSpeedRestrictionType.AtOrAbove)
            || (sequenced.RevertResume == SpeedResumeKind.ExceptSpeed)
        )
        {
            return;
        }

        aircraft.Procedure.LastCrossedPublishedSpeedKts = ClampFixSpeedToApproachFloor(aircraft, crossed.SpeedKts);
    }

    /// <summary>
    /// The assigned speed past a controller crossing under a via clearance: the next controller crossing's speed, else
    /// none. An explicit ATC speed and SMAX's re-arm on <paramref name="crossed"/> keep their own. With neither, a speed the
    /// fix reverted to is an earlier crossing's, which has ended too, or one ATC has since cancelled.
    /// </summary>
    private static void MoveAssignedSpeedPastControllerCrossing(AircraftState aircraft, NavigationTarget crossed, List<NavigationTarget> route)
    {
        NavigationTarget? next = route.Find(IsControllerSetSpeed);
        bool moves = !aircraft.Targets.HasExplicitSpeedCommand || CrossingBeforeExceptSpeedEnd(aircraft, route, next);
        if (moves && !crossed.RevertSpeedMax)
        {
            aircraft.Targets.AssignedSpeed = next?.SpeedRestriction?.SpeedKts;
        }
    }

    /// <summary>
    /// Whether <paramref name="next"/> is a crossing of the transmission that assigned the explicit speed in force, lying
    /// before that transmission's DVXM end (<see cref="SpeedResumeKind.ExceptSpeed"/>): the DVXM's speed comes back only past
    /// the last such crossing, so each crossing before it is flown at its own speed, as without the DVXM.
    /// </summary>
    private static bool CrossingBeforeExceptSpeedEnd(AircraftState aircraft, List<NavigationTarget> route, NavigationTarget? next)
    {
        int index = (next is null) ? -1 : route.IndexOf(next);
        int end = route.FindIndex(f => f.RevertResume == SpeedResumeKind.ExceptSpeed);
        return (index >= 0) && (end > index) && (next?.SpeedTransmissionId is { } id) && (aircraft.Targets.AssignedSpeedTransmissionId == id);
    }

    /// <summary>
    /// What the aircraft flies laterally once its last route fix is sequenced and no approach clearance is pending. An FM
    /// terminator (most US STARs) wins: fly the published outbound course and await vectors, instead of holding the
    /// heading the aircraft happened to arrive on. An IFR route ending at the cleared destination airport itself holds
    /// there (<see cref="HoldsAtRouteEndAirport"/>). Otherwise an IFR pilot with a cleared destination turns direct to it at
    /// once (<see cref="ResolveDirectToClearedDestination"/>), leaving the altitude as it is; failing all three, it flies straight.
    /// </summary>
    private static void ApplyRouteEndLateral(AircraftState aircraft, NavigationTarget sequenced, List<NavigationTarget> route)
    {
        RouteEndLateral kind = ClassifyRouteEnd(aircraft, sequenced, out (NavigationTarget? Direct, string? Refusal) resolved);
        switch (kind)
        {
            case RouteEndLateral.ClearanceLimitHold:
            case RouteEndLateral.AirportHold:
                StartClearanceLimitHold(aircraft, sequenced);
                break;
            case RouteEndLateral.TerminalCourse:
                // The classifier returns TerminalCourse only when the fix carries one.
                aircraft.Targets.TargetTrueHeading = new MagneticHeading(sequenced.TerminalCourseMagnetic!.Value).ToTrue(aircraft.Declination);
                break;
            case RouteEndLateral.DirectToDestination:
            case RouteEndLateral.Straight:
                if (resolved.Direct is { } direct)
                {
                    // Turn toward the airport now; the steering on the next tick corrects the heading for wind.
                    route.Add(direct);
                    aircraft.Targets.TargetTrueHeading = new TrueHeading(GeoMath.BearingTo(aircraft.Position, direct.Position));
                    string lastFix = PhraseologyVerbalizer.FixDisplayTextUpper(sequenced.Name);
                    aircraft.PendingWarnings.Add($"{aircraft.Callsign}: reached the end of its route at {lastFix}; now flying direct {direct.Name}");
                }
                else
                {
                    LogNoDirectToClearedDestination(aircraft, sequenced, resolved.Refusal);
                    aircraft.Targets.TargetTrueHeading = null;
                }

                break;
            default:
                throw new UnreachableException($"route-end branch {kind} has no handling");
        }
    }

    /// <summary>What an aircraft flies laterally once its last route fix is sequenced, in ApplyRouteEndLateral's order.</summary>
    internal enum RouteEndLateral
    {
        ClearanceLimitHold,
        TerminalCourse,
        AirportHold,
        DirectToDestination,
        Straight,
    }

    /// <summary>
    /// The branch <see cref="ApplyRouteEndLateral"/> takes when <paramref name="last"/> is sequenced as the route's last
    /// target: the clearance-limit hold for an IFR clearance-limit direct, then its terminal course, then the hold at the
    /// destination airport, then the direct to the cleared destination, else straight on. No side effects.
    /// </summary>
    internal static RouteEndLateral ClassifyRouteEnd(AircraftState aircraft, NavigationTarget last) => ClassifyRouteEnd(aircraft, last, out _);

    /// <summary>
    /// <see cref="ClassifyRouteEnd(AircraftState, NavigationTarget)"/> together with the direct-to-cleared-destination
    /// resolution it made: <paramref name="resolved"/> is the default when the branch never gets that far.
    /// </summary>
    private static RouteEndLateral ClassifyRouteEnd(
        AircraftState aircraft,
        NavigationTarget last,
        out (NavigationTarget? Direct, string? Refusal) resolved
    )
    {
        resolved = default;
        if (last.IsClearanceLimitDirect && !aircraft.FlightPlan.IsVfr)
        {
            return RouteEndLateral.ClearanceLimitHold;
        }

        if (last.TerminalCourseMagnetic is not null)
        {
            return RouteEndLateral.TerminalCourse;
        }

        if (HoldsAtRouteEndAirport(aircraft, last))
        {
            return RouteEndLateral.AirportHold;
        }

        resolved = ResolveDirectToClearedDestination(aircraft, last);
        return resolved.Direct is not null ? RouteEndLateral.DirectToDestination : RouteEndLateral.Straight;
    }

    /// <summary>
    /// How long before the clearance limit, in minutes, a pilot with no further clearance starts slowing to cross it at
    /// holding speed (AIM 5-3-8.a.4).
    /// </summary>
    internal const double ClearanceLimitSlowdownMinutes = 3.0;

    /// <summary>
    /// How long before the clearance limit, in minutes, a pilot with no further clearance asks for it: a judgement call
    /// mirroring 7110.65 §4-6-2.a, which has the controller issue holding instructions at least 5 minutes before the limit.
    /// </summary>
    internal const double FurtherClearanceRequestMinutes = 5.0;

    /// <summary>
    /// How near the cleared destination's reference point, in nm, a route target named for that airport must lie to be the
    /// airport rather than a NAVAID sharing its name (AIM 4-4-3.a): a judgement call, not a cited value.
    /// </summary>
    internal const double DestinationAirportMatchNm = 1.0;

    /// <summary>
    /// Whether <paramref name="target"/> is the aircraft's cleared destination airport: named for it and within
    /// <see cref="DestinationAirportMatchNm"/> of its reference point.
    /// </summary>
    internal static bool IsClearedDestinationAirport(AircraftState aircraft, NavigationTarget target)
    {
        string dest = aircraft.ClearedDestination;
        if (!NavigationDatabase.AirportIdsMatch(target.Name, dest) || (NavigationDatabase.Instance.GetAirportPosition(dest) is not { } pos))
        {
            return false;
        }

        return GeoMath.DistanceNm(target.Position, new LatLon(pos.Lat, pos.Lon)) <= DestinationAirportMatchNm;
    }

    /// <summary>
    /// Whether an IFR aircraft whose route ends at <paramref name="target"/>, its cleared destination airport, holds there
    /// on crossing it (AIM 5-3-8.a.3): no approach clearance pending, no active military route, and nothing in
    /// <see cref="RouteEndDirectRefusalByState"/>.
    /// </summary>
    internal static bool HoldsAtRouteEndAirport(AircraftState aircraft, NavigationTarget target) =>
        !aircraft.FlightPlan.IsVfr
        && (aircraft.Approach.PendingClearance is null)
        && !aircraft.MilitaryRoute.IsActive
        && IsClearedDestinationAirport(aircraft, target)
        && (RouteEndDirectRefusalByState(aircraft) is null);

    /// <summary>
    /// Whether the route's only remaining target is the aircraft's clearance limit: the clearance-limit direct, or a
    /// route end at the cleared destination where it will hold (<see cref="HoldsAtRouteEndAirport"/>).
    /// </summary>
    internal static bool IsLastTargetTheClearanceLimit(AircraftState aircraft)
    {
        List<NavigationTarget> route = aircraft.Targets.NavigationRoute;
        return (route.Count == 1) && (route[0].IsClearanceLimitDirect || HoldsAtRouteEndAirport(aircraft, route[0]));
    }

    /// <summary>The minutes of flight at the present ground speed from the aircraft to <paramref name="target"/>.</summary>
    internal static double MinutesTo(AircraftState aircraft, LatLon target) =>
        GeoMath.DistanceNm(aircraft.Position, target) / aircraft.GroundSpeed * 60.0;

    /// <summary>
    /// An IFR aircraft flying to its clearance limit (the direct, or a route end at the destination) lowers its target
    /// speed to holding speed once it is within <see cref="ClearanceLimitSlowdownMinutes"/> of the airport, unless ATC
    /// assigned a speed.
    /// </summary>
    private static void SlowForClearanceLimit(AircraftState aircraft, NavigationTarget clearanceLimit)
    {
        if (aircraft.FlightPlan.IsVfr || aircraft.Targets.HasExplicitSpeedCommand || (aircraft.GroundSpeed < 1))
        {
            return;
        }

        if (MinutesTo(aircraft, clearanceLimit.Position) > ClearanceLimitSlowdownMinutes)
        {
            return;
        }

        if (aircraft.Targets.TargetMach is not null)
        {
            Commands.FlightCommandHandler.EndMachHoldAndSpeedMax(aircraft);
        }

        double maxHold = AircraftPerformance.HoldingSpeed(aircraft.AircraftType, AircraftPerformance.HoldingLimitAltitudeFt(aircraft, null));
        if ((aircraft.Targets.TargetSpeed is null) || (aircraft.Targets.TargetSpeed > maxHold))
        {
            aircraft.Targets.TargetSpeed = maxHold;
        }
    }

    /// <summary>
    /// Holds over the airport at the clearance limit just reached (the direct, or a route end at the destination; AIM
    /// 5-3-8): on the course the aircraft approached it on, right turns, the altitude-standard leg, at the altitude in force.
    /// </summary>
    private static void StartClearanceLimitHold(AircraftState aircraft, NavigationTarget clearanceLimit)
    {
        double course = clearanceLimit.ArrivalTrueCourse ?? aircraft.TrueTrack.Degrees;
        var phase = new HoldingPatternPhase
        {
            FixName = clearanceLimit.Name,
            FixLat = clearanceLimit.Position.Lat,
            FixLon = clearanceLimit.Position.Lon,
            InboundCourse = (int)Math.Round(course) % 360,
            LegLength = Commands.NavigationCommandHandler.StandardHoldLegMinutes(aircraft.Targets.AssignedAltitude ?? aircraft.Altitude),
            IsMinuteBased = true,
            Direction = TurnDirection.Right,
            Entry = null,
            IsClearanceLimitHold = true,
        };
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "{Callsign}: holding over {Airport} at the clearance limit, inbound {Course:000} true, {Leg} min legs",
                aircraft.Callsign,
                clearanceLimit.Name,
                phase.InboundCourse,
                phase.LegLength
            );
        }
        Commands.NavigationCommandHandler.InstallHoldingPhase(aircraft, phase);
    }

    /// <summary>
    /// The clearance-limit direct to <paramref name="airportId"/> (<see cref="NavigationTarget.IsClearanceLimitDirect"/>),
    /// with the course of its leg from <paramref name="origin"/> at the airport (none when the origin is at the airport), or
    /// null when the airport has no position.
    /// </summary>
    internal static NavigationTarget? ClearanceLimitDirectTo(string airportId, LatLon origin)
    {
        if (NavigationDatabase.Instance.GetAirportPosition(airportId) is not { } pos)
        {
            return null;
        }

        var airport = new LatLon(pos.Lat, pos.Lon);
        bool hasLeg = GeoMath.DistanceNm(origin, airport) >= NavArrivalNm;
        return new NavigationTarget
        {
            Name = airportId,
            Position = airport,
            IsClearanceLimitDirect = true,
            ArrivalTrueCourse = hasLeg ? (GeoMath.BearingTo(airport, origin) + 180) % 360 : null,
        };
    }

    /// <summary>
    /// The debug line for a route that ran out with no direct to the cleared destination: the reason
    /// <see cref="ResolveDirectToClearedDestination"/> refused it, or no airport position when it gave none.
    /// </summary>
    private static void LogNoDirectToClearedDestination(AircraftState aircraft, NavigationTarget sequenced, string? refusal)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "{Callsign}: route ended at {Fix}, no direct to cleared destination '{Destination}': {Reason}",
                aircraft.Callsign,
                sequenced.Name,
                aircraft.ClearedDestination,
                refusal ?? "no airport position"
            );
        }
    }

    /// <summary>
    /// The one-fix route to the pilot's cleared destination when its route has run out, without the log line a refusal gets
    /// at route end (<see cref="LogNoDirectToClearedDestination"/>): the direct, or null with its reason (a VFR aircraft, or
    /// one in <see cref="RouteEndDirectRefusalByState"/> or <see cref="RouteEndDirectRefusalByClearance"/>), or null with
    /// none when the destination has no airport position. No side effects.
    /// </summary>
    private static (NavigationTarget? Direct, string? Refusal) ResolveDirectToClearedDestination(AircraftState aircraft, NavigationTarget sequenced)
    {
        string? refusal = aircraft.FlightPlan.IsVfr
            ? "VFR"
            : (RouteEndDirectRefusalByState(aircraft) ?? RouteEndDirectRefusalByClearance(aircraft, sequenced));
        return refusal is null ? (ClearanceLimitDirectTo(aircraft.ClearedDestination, aircraft.Position), null) : (null, refusal);
    }

    /// <summary>
    /// Why the aircraft's own state keeps it off a direct at route end, or null: a shadow or an aircraft on the ground, a
    /// phase other than the departure climb (an approach, pattern or hold owns its route), or an assigned heading.
    /// </summary>
    private static string? RouteEndDirectRefusalByState(AircraftState aircraft)
    {
        if (aircraft.IsShadow)
        {
            return "live-traffic shadow";
        }

        if (aircraft.IsOnGround)
        {
            return "on the ground";
        }

        if (aircraft.Phases?.CurrentPhase is { } phase and not (Phases.Tower.InitialClimbPhase or Phases.Tower.DepartureProcedurePhase))
        {
            return $"phase {phase.Name}";
        }

        return aircraft.Targets.AssignedMagneticHeading is not null ? "assigned heading" : null;
    }

    /// <summary>
    /// Why the clearance keeps the aircraft off a direct at route end, or null: an active military route, no cleared
    /// destination, or a last fix that is the destination itself.
    /// </summary>
    private static string? RouteEndDirectRefusalByClearance(AircraftState aircraft, NavigationTarget sequenced)
    {
        if (aircraft.MilitaryRoute.IsActive)
        {
            return "military route active";
        }

        if (string.IsNullOrEmpty(aircraft.ClearedDestination))
        {
            return "no cleared destination";
        }

        return IsClearedDestinationAirport(aircraft, sequenced) ? "last fix is the destination" : null;
    }

    private static void ClearProcedureState(AircraftState aircraft)
    {
        aircraft.Procedure.ActiveStarId = null;
        aircraft.Procedure.StarViaMode = false;
        aircraft.Procedure.StarViaTransmissionId = null;
        aircraft.Procedure.StarViaFloor = null;
        // A climb via still below its top stays in force when the route ends at the SID's last constrained fix: that fix's
        // ceiling applied only up to the fix, and the climb goes on to the top altitude (AIM 5-2-9.h.8; P/CG TOP ALTITUDE;
        // 7110.65 4-5-7.h). The SID stays named with it, so a vector without an altitude still takes the 5-6-2 handling
        // (CommandDispatcher.CheckVectoringWarning) and a check-in still names the departure. Reaching the top ends it
        // (ApplyClimbViaAltitude); a new altitude assignment ends it through CancelViaClearances, and a vector through
        // FlightCommandHandler.ClearActiveProcedure.
        if (!ClimbViaInForceBelowTop(aircraft))
        {
            aircraft.Procedure.ActiveSidId = null;
            aircraft.Procedure.DepartureRunway = null;
            aircraft.Procedure.SidViaMode = false;
            aircraft.Procedure.ClimbViaTopFromTdls = false;
            aircraft.Procedure.SidViaCeiling = null;
            aircraft.Procedure.ClimbViaTargetFt = null;
            aircraft.Procedure.ClimbViaTransmissionId = null;
        }
        // Keep the destination-runway datablock when the aircraft is still committed to a runway
        // (e.g. a pattern-entry route draining onto final): nulling it here blanked the runway during
        // the final approach after an EF/CLAND-to-runway entry (#292). Only clear it once the aircraft
        // has no assigned runway at all.
        if (aircraft.Phases?.AssignedRunway is null)
        {
            aircraft.Procedure.SetDestinationRunway(null, fromStar: false);
        }
        aircraft.Procedure.LastProcedureSpeedKts = null;
        aircraft.Procedure.LastCrossedPublishedSpeedKts = null;
    }

    /// <summary>Constant for bank angle formula: (π/180) × 1.6878 / 32.174 ≈ 0.0009156.</summary>
    private const double BankAngleCoeff = Math.PI / 180.0 * 1.6878 / 32.174;

    /// <summary>
    /// Ground-speed threshold below which a ground aircraft is considered
    /// stationary and cannot rotate. Nosewheel steering requires forward
    /// motion; differential-brake or tiller turns need some thrust overcoming
    /// rolling friction. Helicopters on the ground must be rolling as well —
    /// hover turns only happen in the air. A tight threshold (0.1 kt) avoids
    /// forbidding rotation in the last sliver of a taxi deceleration while
    /// still catching the fully-stopped case that causes stale
    /// <see cref="ControlTargets.TargetTrueHeading"/> values to drift a parked
    /// aircraft's heading.
    /// </summary>
    public const double StationaryGroundSpeedKts = 0.1;

    private static void UpdateHeading(AircraftState aircraft, AircraftCategory cat, double deltaSeconds, TurnModel turnModel)
    {
        TrueHeading? target = aircraft.Targets.TargetTrueHeading;
        if (target is null)
        {
            aircraft.BankAngle = 0;
            aircraft.AppliedTurnRateDegPerSec = null;
            return;
        }

        if (IsStationaryOnGround(aircraft))
        {
            aircraft.BankAngle = 0;
            aircraft.AppliedTurnRateDegPerSec = null;
            return;
        }

        double goal = target.Value.Degrees;
        if (SteersOnGround(aircraft, cat, turnModel))
        {
            UpdateGroundSteering(aircraft, cat, deltaSeconds, goal);
            return;
        }

        bool ramp = (turnModel == TurnModel.Ramp) && UsesTurnRamp(aircraft, cat);
        TurnToward(aircraft, deltaSeconds, goal, ramp, DefaultTurnLimits(aircraft, cat));
    }

    /// <summary>
    /// Whether the aircraft is on the ground at zero ground speed, where it cannot physically pivot in place: rotation is
    /// rejected even if an upstream phase left a stale target heading — the physics contract is the last line of defence
    /// against "aircraft pirouettes while parked" artifacts. Airborne helicopters at zero ground speed (hover) are
    /// unaffected because IsOnGround is false.
    /// </summary>
    private static bool IsStationaryOnGround(AircraftState aircraft) => aircraft.IsOnGround && (aircraft.GroundSpeed < StationaryGroundSpeedKts);

    /// <summary>
    /// Whether the heading change is nose-wheel steering (<see cref="UpdateGroundSteering"/>): under
    /// <see cref="TurnModel.Ramp"/>, on the ground, and not a helicopter (which pedal-turns instantly on its wheels).
    /// </summary>
    private static bool SteersOnGround(AircraftState aircraft, AircraftCategory cat, TurnModel turnModel) =>
        (turnModel == TurnModel.Ramp) && aircraft.IsOnGround && (cat != AircraftCategory.Helicopter);

    /// <summary>
    /// The full rate (degrees per second) an airborne turn of <paramref name="aircraft"/> flies now: the controller's or the
    /// phase's override (<see cref="ControlTargets.TurnRateOverride"/>), else its type's standard rate.
    /// </summary>
    internal static double TurnRateFor(AircraftState aircraft, AircraftCategory cat) =>
        aircraft.Targets.TurnRateOverride ?? AircraftPerformance.TurnRate(aircraft.AircraftType, cat);

    /// <summary>
    /// The turn limits of every turn but a ramped ground steer: the full rate is the phase's override or the type's
    /// standard rate, and the roll acceleration reaches it in the category's roll-in time.
    /// </summary>
    private static TurnLimits DefaultTurnLimits(AircraftState aircraft, AircraftCategory cat)
    {
        double turnRate = TurnRateFor(aircraft, cat);
        return new TurnLimits(turnRate, turnRate / CategoryPerformance.RollInSeconds(cat));
    }

    /// <summary>Within this many degrees a ground heading counts as written onto its target (floating-point equality).</summary>
    private const double GroundSteerOnTargetDeg = 1e-9;

    /// <summary>
    /// Ground steering under <see cref="TurnModel.Ramp"/> for a non-helicopter rolling on its wheels. At or above
    /// <see cref="CategoryPerformance.SlowTurnSpeedKts"/> the nose swings through the ramp (<see cref="GroundSteerLimits"/>):
    /// the yaw rate builds, holds and eases out, and passes through zero before it reverses. Below it (a creep) the turn
    /// stays the instant one, at the same ceiling the ramp steers at, and the rate it turned at, signed heading change over
    /// the tick, is written as the applied rate, capped at the rate the ramp can still brake to a stop from in the turn left
    /// after the step (<see cref="BrakableRateDegPerSec"/>), so the ramp takes over from a rate it can stop within the
    /// remaining turn once the aircraft speeds up rather than carrying the nose past the target. A heading already on the
    /// target (within <see cref="GroundSteerOnTargetDeg"/>, a pose written onto it) while more than one tick's rate step is
    /// still on is finished as it stands: the heading is not moved, so a pose a ground navigator wrote this tick is never
    /// pushed past its target, and the rate bleeds toward zero by one rate step a tick (never past it), so a stale rate
    /// never seeds the next turn. The tolerance is far inside <see cref="RampFinishDeg"/> on purpose: the ramp's own
    /// roll-out comes within that with more than a step still on, and must keep easing out rather than freeze there.
    /// </summary>
    private static void UpdateGroundSteering(AircraftState aircraft, AircraftCategory cat, double deltaSeconds, double goal)
    {
        TurnLimits limits = GroundSteerLimits(aircraft, cat);
        if (aircraft.GroundSpeed < CategoryPerformance.SlowTurnSpeedKts)
        {
            double before = aircraft.TrueHeading.Degrees;
            TurnToward(aircraft, deltaSeconds, goal, ramp: false, limits);
            double step = NormalizeAngle(aircraft.TrueHeading.Degrees - before);
            aircraft.AppliedTurnRateDegPerSec = CreepAppliedRateDegPerSec(step, goal - aircraft.TrueHeading.Degrees, deltaSeconds, limits);
            return;
        }

        bool onTarget = Math.Abs(NormalizeAngle(goal - aircraft.TrueHeading.Degrees)) < GroundSteerOnTargetDeg;
        double carried = aircraft.AppliedTurnRateDegPerSec ?? 0;
        double rateStep = limits.RollAccelDegPerSec2 * deltaSeconds;
        if (onTarget && (Math.Abs(carried) > rateStep))
        {
            aircraft.AppliedTurnRateDegPerSec = carried - (Math.Sign(carried) * rateStep);
            return;
        }

        TurnToward(aircraft, deltaSeconds, goal, ramp: true, limits);
    }

    /// <summary>
    /// The rate a creep turn records: the signed heading change over the tick (<paramref name="stepDeg"/>), capped at the
    /// ramp's discrete braking rate for the turn still left after the step, so the ramp that takes over above
    /// <see cref="CategoryPerformance.SlowTurnSpeedKts"/> can brake to a stop within the turn instead of swinging past it.
    /// The turn still left is measured along the step's direction, so a turn ordered the long way round (a preferred turn
    /// direction) is not capped by the short way's smaller remainder.
    /// </summary>
    /// <param name="stepDeg">The signed heading change the creep turn made this tick.</param>
    /// <param name="remainingDeg">The signed remaining heading change after the step.</param>
    /// <param name="deltaSeconds">The tick length.</param>
    /// <param name="limits">The ground steer's rate limits.</param>
    /// <returns>The signed rate written as the applied rate, deg/s.</returns>
    private static double CreepAppliedRateDegPerSec(double stepDeg, double remainingDeg, double deltaSeconds, TurnLimits limits)
    {
        double signedRemaining = NormalizeAngle(remainingDeg);
        double remaining = ((stepDeg * signedRemaining) < 0) ? (360.0 - Math.Abs(signedRemaining)) : Math.Abs(signedRemaining);
        double brakable = Math.Max(0, BrakableRateDegPerSec(remaining, limits.RollAccelDegPerSec2, deltaSeconds));
        return Math.Sign(stepDeg) * Math.Min(Math.Abs(stepDeg) / deltaSeconds, brakable);
    }

    /// <summary>
    /// A ground steer's limits: the full rate is <see cref="CategoryPerformance.GroundSteerRateCeilingDegPerSec"/> (the
    /// phase's override or the category ceiling, capped by lateral acceleration and by v/R at the ground speed), and the yaw
    /// acceleration reaches the category's <see cref="CategoryPerformance.GroundTurnRate"/> in
    /// <see cref="CategoryPerformance.GroundSteerRampSeconds"/>.
    /// </summary>
    private static TurnLimits GroundSteerLimits(AircraftState aircraft, AircraftCategory cat)
    {
        double maxRate = CategoryPerformance.GroundSteerRateCeilingDegPerSec(
            cat,
            aircraft.AircraftType,
            aircraft.GroundSpeed,
            aircraft.Targets.TurnRateOverride
        );
        return new TurnLimits(maxRate, CategoryPerformance.GroundTurnRate(cat) / CategoryPerformance.GroundSteerRampSeconds(cat));
    }

    /// <summary>
    /// One tick of a turn toward <paramref name="goal"/>: the snap when the turn is finished, otherwise a ramped or an
    /// instant step within <paramref name="limits"/>.
    /// </summary>
    private static void TurnToward(AircraftState aircraft, double deltaSeconds, double goal, bool ramp, TurnLimits limits)
    {
        double diff = NormalizeAngle(goal - aircraft.TrueHeading.Degrees);
        if (IsTurnFinished(aircraft, diff, ramp, limits.RollAccelDegPerSec2 * deltaSeconds))
        {
            SnapToTarget(aircraft, goal, ramp);
            return;
        }

        if (ramp)
        {
            ApplyRampedTurn(aircraft, deltaSeconds, RampErrorDeg(aircraft, diff), goal, limits);
            return;
        }

        ApplyInstantTurn(aircraft, deltaSeconds, diff, limits.MaxRateDegPerSec);
    }

    /// <summary>
    /// A turn's rate limits: the full rate (the type's standard rate or the phase's override) and, under the ramp, the roll
    /// acceleration that reaches it in the category's roll-in time.
    /// </summary>
    private readonly record struct TurnLimits(double MaxRateDegPerSec, double RollAccelDegPerSec2);

    /// <summary>
    /// Heading reached: on the target, no turn direction bias (the assigned heading stays, so it persists in the UI and the
    /// autopilot until the controller issues a new instruction), wings level, and under the ramp a zero applied rate.
    /// </summary>
    private static void SnapToTarget(AircraftState aircraft, double goal, bool ramp)
    {
        aircraft.TrueHeading = new TrueHeading(goal);
        aircraft.Targets.PreferredTurnDirection = null;
        aircraft.BankAngle = 0;
        aircraft.AppliedTurnRateDegPerSec = ramp ? 0 : null;
    }

    /// <summary>
    /// One tick of an instant-rate turn: the full rate from the first tick, the last step clipped to the remaining
    /// difference, and the bank of the full rate.
    /// </summary>
    private static void ApplyInstantTurn(AircraftState aircraft, double deltaSeconds, double diff, double turnRate)
    {
        aircraft.AppliedTurnRateDegPerSec = null;
        double maxTurn = turnRate * deltaSeconds;

        double direction = ResolveDirection(diff, aircraft.Targets.PreferredTurnDirection);

        double turnAmount = Math.Min(Math.Abs(diff), maxTurn) * direction;

        aircraft.TrueHeading = new TrueHeading(aircraft.TrueHeading.Degrees + turnAmount);

        // Compute bank angle: atan(TAS_kts × turnRate_deg/s × coeff)
        double tasKts = WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
        double bankMag = Math.Atan(tasKts * turnRate * BankAngleCoeff) * (180.0 / Math.PI);
        aircraft.BankAngle = bankMag * direction;
    }

    /// <summary>Within this many degrees of the target, a ramped turn whose rate has eased out snaps onto the target.</summary>
    private const double RampFinishDeg = 0.1;

    /// <summary>
    /// Whether the turn ends this tick with a snap onto the target. The instant model snaps within
    /// <see cref="HeadingSnapDeg"/>; a ramped turn keeps rolling out until it is within <see cref="RampFinishDeg"/> and its
    /// applied rate is at most one tick's roll step (<paramref name="maxRateStep"/>), so the wings are level at the target.
    /// </summary>
    private static bool IsTurnFinished(AircraftState aircraft, double diff, bool ramp, double maxRateStep)
    {
        if (!ramp)
        {
            return Math.Abs(diff) < HeadingSnapDeg;
        }

        return (Math.Abs(diff) < RampFinishDeg) && (Math.Abs(aircraft.AppliedTurnRateDegPerSec ?? 0) <= maxRateStep);
    }

    /// <summary>
    /// The signed remaining heading change a ramped turn steers by: the long way round when the resolved direction says so
    /// (a preferred turn direction), otherwise the short difference itself. Within <see cref="HeadingSnapDeg"/> the
    /// preferred direction is spent and cleared, so a rolling-out turn settling onto its target, or a target moving back
    /// across the heading, never sets off round the circle.
    /// </summary>
    private static double RampErrorDeg(AircraftState aircraft, double diff)
    {
        if (Math.Abs(diff) < HeadingSnapDeg)
        {
            aircraft.Targets.PreferredTurnDirection = null;
        }

        double direction = ResolveDirection(diff, aircraft.Targets.PreferredTurnDirection);
        bool longWay = (direction * diff) < 0;
        return longWay ? direction * (360.0 - Math.Abs(diff)) : diff;
    }

    /// <summary>
    /// Whether an airborne aircraft's heading change rolls in and out under <see cref="TurnModel.Ramp"/>: not a helicopter
    /// below <see cref="CategoryPerformance.HelicopterInstantTurnBelowIndicatedAirspeedKts"/> (hovering, air-taxiing or
    /// slow, where the turn is a yaw rather than a banked turn). On the ground it is false: a non-helicopter's nose-wheel
    /// steering ramps in <see cref="UpdateGroundSteering"/>, and a helicopter on its wheels pedal-turns instantly.
    /// </summary>
    private static bool UsesTurnRamp(AircraftState aircraft, AircraftCategory cat)
    {
        if (aircraft.IsOnGround)
        {
            return false;
        }

        return (cat != AircraftCategory.Helicopter)
            || (aircraft.IndicatedAirspeed >= CategoryPerformance.HelicopterInstantTurnBelowIndicatedAirspeedKts);
    }

    /// <summary>
    /// One tick of a ramped turn. The commanded rate is the full rate, or less near the target on the discrete braking law
    /// sqrt(2 * alpha * remaining + (alpha * dt / 2)^2) - alpha * dt / 2, which accounts for the heading the aircraft moves
    /// within the tick, so it arrives with at most one roll step (alpha * dt) of rate left. The applied rate steps toward the
    /// command by at most alpha * dt, so a reversal passes through zero rate, and the bank follows the applied rate. A step
    /// that would pass the target lands exactly on it once the rate is down to one roll step; with more rate on (a target
    /// inside the braking distance), the aircraft rolls out past the target and the law brings it back, never holding the
    /// heading while banked.
    /// </summary>
    /// <param name="errDeg">The signed remaining heading change, positive right, on the side the turn is going.</param>
    private static void ApplyRampedTurn(AircraftState aircraft, double deltaSeconds, double errDeg, double goal, TurnLimits limits)
    {
        double remaining = Math.Abs(errDeg);
        double sign = Math.Sign(errDeg);
        double maxStep = limits.RollAccelDegPerSec2 * deltaSeconds;
        double applied = StepRampedRate(
            aircraft.AppliedTurnRateDegPerSec ?? 0,
            errDeg,
            limits.MaxRateDegPerSec,
            limits.RollAccelDegPerSec2,
            deltaSeconds
        );

        double turn = applied * deltaSeconds;
        bool reachesTarget = (Math.Abs(turn) >= remaining) && ((turn * sign) >= 0);
        aircraft.TrueHeading =
            (reachesTarget && (Math.Abs(applied) <= maxStep)) ? new TrueHeading(goal) : new TrueHeading(aircraft.TrueHeading.Degrees + turn);
        aircraft.AppliedTurnRateDegPerSec = applied;

        double tasKts = WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
        aircraft.BankAngle = Math.Atan(tasKts * applied * BankAngleCoeff) * (180.0 / Math.PI);
    }

    /// <summary>
    /// The ramp's rate law, shared by the airborne roll-in and ground steering: the commanded rate is
    /// <paramref name="maxRateDegPerSec"/>, or less near the target on the discrete braking law
    /// sqrt(2 * alpha * remaining + (alpha * dt / 2)^2) - alpha * dt / 2, and the applied rate steps from
    /// <paramref name="appliedDegPerSec"/> toward it by at most alpha * dt, so a reversal passes through zero.
    /// </summary>
    /// <param name="appliedDegPerSec">The signed rate on now, deg/s.</param>
    /// <param name="errDeg">The signed remaining heading change, positive right.</param>
    /// <param name="maxRateDegPerSec">The full rate the turn may reach.</param>
    /// <param name="accelDegPerSec2">The rate acceleration alpha.</param>
    /// <param name="deltaSeconds">The tick length.</param>
    /// <returns>The signed rate applied this tick, deg/s.</returns>
    internal static double StepRampedRate(
        double appliedDegPerSec,
        double errDeg,
        double maxRateDegPerSec,
        double accelDegPerSec2,
        double deltaSeconds
    )
    {
        double remaining = Math.Abs(errDeg);
        double sign = Math.Sign(errDeg);
        double maxStep = accelDegPerSec2 * deltaSeconds;
        double brakingRate = BrakableRateDegPerSec(remaining, accelDegPerSec2, deltaSeconds);
        double commanded = sign * Math.Min(maxRateDegPerSec, brakingRate);

        double step = commanded - appliedDegPerSec;
        return Math.Abs(step) <= maxStep ? commanded : appliedDegPerSec + (Math.Sign(step) * maxStep);
    }

    /// <summary>
    /// The fastest rate the ramp can still brake to a stop from within <paramref name="remainingDeg"/>, on the discrete law
    /// it commands by: sqrt(2 * alpha * remaining + (alpha * dt / 2)^2) - alpha * dt / 2.
    /// </summary>
    /// <param name="remainingDeg">The remaining heading change, deg.</param>
    /// <param name="accelDegPerSec2">The rate acceleration alpha, deg/s^2.</param>
    /// <param name="deltaSeconds">The tick length.</param>
    /// <returns>The brakable rate, deg/s, zero at a remaining turn of zero.</returns>
    private static double BrakableRateDegPerSec(double remainingDeg, double accelDegPerSec2, double deltaSeconds)
    {
        double maxStep = accelDegPerSec2 * deltaSeconds;
        return Math.Sqrt((2.0 * accelDegPerSec2 * remainingDeg) + (maxStep * maxStep / 4.0)) - (maxStep / 2.0);
    }

    private static void UpdateAltitude(AircraftState aircraft, AircraftCategory cat, double deltaSeconds)
    {
        if (aircraft.IsOnGround)
        {
            aircraft.VerticalSpeed = 0;
            return;
        }

        double? target = ResolveAltitudeGoal(aircraft);
        if (target is null)
        {
            aircraft.VerticalSpeed = 0;
            return;
        }

        double current = aircraft.Altitude;
        double clearedGoal = target.Value;
        (double rate, bool profileRate) = BaseVerticalRate(aircraft, cat, climbing: clearedGoal > current);

        // 14 CFR 91.117(a) backstop: an aircraft too fast to slow to 250 by 10,000 ft levels there until it has. The
        // hold is derived every tick and changes no stored target, so the cleared descent resumes on its own.
        bool heldForSpeed = HoldsAtTenThousandForSpeed(aircraft, cat, clearedGoal, rate);
        LogSpeedHoldRelease(aircraft, clearedGoal, heldForSpeed);
        double goal = heldForSpeed ? Math.Max(clearedGoal, TenThousandFt) : clearedGoal;
        double diff = goal - current;

        if (Math.Abs(diff) < AltitudeSnapFt)
        {
            if (heldForSpeed)
            {
                LevelAtTenThousandForSpeed(aircraft, goal);
                return;
            }

            aircraft.Altitude = goal;
            aircraft.VerticalSpeed = 0;
            aircraft.Targets.TargetAltitude = null;
            aircraft.Targets.DesiredVerticalRate = null;
            aircraft.Procedure.IsExpediting = false;
            return;
        }

        bool climbing = diff > 0;

        // AIM 4-4-10.d: fly the optimum rate to 1,000 ft above/below the assigned altitude,
        // "and then attempt to descend or climb at a rate of between 500 and 1,500 fpm until
        // the assigned altitude is reached." Taper proportionally to the remaining altitude
        // (1,500 fpm entering the band, floored at 500) so the Mode C readout winds down
        // instead of cutting from full rate to level in one tick. Scoped to free flight
        // leveling at an assigned altitude: never raises an already gentle rate, and never
        // reinterprets a phase's vertical path — approach/landing phases fly segments in the
        // last 1,000 ft AGL that must not be flattened (a tapered short final floats the
        // touchdown hundreds of feet long).
        if (profileRate && (aircraft.Phases?.CurrentPhase is null) && Math.Abs(diff) < LevelOffBandFt)
        {
            rate = Math.Min(rate, Math.Max(LevelOffMinFpm, Math.Abs(diff) * (LevelOffMaxFpm / LevelOffBandFt)));
        }

        double feetPerSec = rate / 60.0;
        double maxChange = feetPerSec * deltaSeconds;
        double change = Math.Min(Math.Abs(diff), maxChange);

        if (climbing)
        {
            aircraft.Altitude += change;
            aircraft.VerticalSpeed = rate;
        }
        else
        {
            // A planner's level hold flies a zero rate toward a lower target: it reads 0, never -0
            aircraft.Altitude -= change;
            aircraft.VerticalSpeed = (rate > 0) ? -rate : 0;
        }
    }

    /// <summary>
    /// The vertical rate (fpm, unsigned) <see cref="UpdateAltitude"/> flies before the level-off taper, and whether it is
    /// the type's profile rate. A phase (or the instructor) owns DesiredVerticalRate; the step climb/descent planners own
    /// PlannedVerticalRate, which is recomputed every tick and only exists while a constrained fix is still in the route.
    /// A phase's rate wins when both are set.
    /// </summary>
    private static (double Rate, bool ProfileRate) BaseVerticalRate(AircraftState aircraft, AircraftCategory cat, bool climbing)
    {
        double? commanded = aircraft.Targets.DesiredVerticalRate ?? aircraft.Targets.PlannedVerticalRate;
        if (commanded is { } desired)
        {
            // 7110.65 §4-5-7 NOTE 4: "'Expedite' is not to be used in lieu of appropriate
            // restrictions." A phase-commanded rate (a glidepath) and a planner-commanded rate (a
            // computed crossing-restriction rate) ARE the appropriate restriction — both are flown
            // verbatim and expedite never scales either.
            return (Math.Abs(desired), false);
        }

        double rate = climbing
            ? AircraftPerformance.ClimbRate(aircraft.AircraftType, cat, aircraft.Altitude)
            : AircraftPerformance.DescentRate(aircraft.AircraftType, cat, aircraft.Altitude);

        if (aircraft.Procedure.IsExpediting)
        {
            rate = CategoryPerformance.ExpediteVerticalRate(cat, rate, climbing);
        }
        else if (!climbing && (aircraft.Phases?.CurrentPhase is not (FinalApproachPhase or LandingPhase)))
        {
            // A profile-rate descent flies no steeper than the normal descent angle; expedite scales the uncapped rate, and
            // the final approach and landing phases' profile-rate segments (the glidepath and flare) are their own
            rate = Math.Min(rate, DescentAngleCapFpm(aircraft, cat, maxAngle: false));
        }

        return (rate, true);
    }

    /// <summary>
    /// True when the aircraft levels at 10,000 ft this tick to slow to 250 KIAS before descending through it (14 CFR
    /// 91.117(a)): it is at or above 10,000 ft, cleared below it, the descent band applies
    /// (<see cref="DescentSpeedLimitBandApplies"/>), it is faster than its release speed (<see cref="SpeedHoldReleaseKts"/>),
    /// and even full deceleration at <paramref name="rateFpm"/> cannot reach the cap by 10,000 ft. An aircraft already level
    /// at 10,000 ft stays held until it has slowed. <paramref name="rateFpm"/> is the rate flown toward the cleared goal
    /// before any taper (<see cref="BaseVerticalRate"/>), the same rate the cap's lead judges by, so the hold's own level-off
    /// does not feed back into either.
    /// </summary>
    private static bool HoldsAtTenThousandForSpeed(AircraftState aircraft, AircraftCategory cat, double clearedGoal, double rateFpm)
    {
        if (
            (aircraft.Altitude < TenThousandFt)
            || (clearedGoal >= TenThousandFt)
            || (aircraft.IndicatedAirspeed <= SpeedHoldReleaseKts(aircraft))
            || !DescentSpeedLimitBandApplies(aircraft)
        )
        {
            return false;
        }

        double aboveFt = aircraft.Altitude - TenThousandFt;
        if (aboveFt <= AltitudeSnapFt)
        {
            return true;
        }

        double fullDecelSeconds =
            (aircraft.IndicatedAirspeed - DescentBandCapKts(aircraft)) / AircraftPerformance.DecelRate(aircraft.AircraftType, cat);
        return (rateFpm > 0) && (aboveFt / (rateFpm / 60.0) < fullDecelSeconds);
    }

    /// <summary>Levels the aircraft at 10,000 ft for <see cref="HoldsAtTenThousandForSpeed"/>, keeping every cleared target.</summary>
    private static void LevelAtTenThousandForSpeed(AircraftState aircraft, double goal)
    {
        if (aircraft.VerticalSpeed != 0)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "{Callsign}: levelling at {Altitude:F0} ft until slowed to {Release} KIAS (IAS {Ias:F1}, was {Rate:F0} fpm)",
                    aircraft.Callsign,
                    goal,
                    SpeedHoldReleaseKts(aircraft),
                    aircraft.IndicatedAirspeed,
                    aircraft.VerticalSpeed
                );
            }
        }

        aircraft.Altitude = goal;
        aircraft.VerticalSpeed = 0;
    }

    /// <summary>Logs the tick an aircraft level at 10,000 ft and cleared below it continues its descent.</summary>
    private static void LogSpeedHoldRelease(AircraftState aircraft, double clearedGoal, bool heldForSpeed)
    {
        if (
            !heldForSpeed
            && (clearedGoal < TenThousandFt)
            && (aircraft.VerticalSpeed == 0)
            && (Math.Abs(aircraft.Altitude - TenThousandFt) < AltitudeSnapFt)
        )
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "{Callsign}: descending below {Altitude:F0} ft to {Goal:F0} ft at IAS {Ias:F1}",
                    aircraft.Callsign,
                    aircraft.Altitude,
                    clearedGoal,
                    aircraft.IndicatedAirspeed
                );
            }
        }
    }

    /// <summary>
    /// The altitude <see cref="UpdateAltitude"/> is currently flying toward, folding the VFR
    /// floor/ceiling band into <see cref="ControlTargets.TargetAltitude"/>. Null means the
    /// aircraft is level and has nowhere to go — which is why command handlers gate on this
    /// rather than on <c>TargetAltitude</c> alone.
    /// </summary>
    internal static double? ResolveAltitudeGoal(AircraftState aircraft)
    {
        double? goal = aircraft.Targets.TargetAltitude;
        if (aircraft.Targets.AltitudeFloor is { } floor)
        {
            goal = goal is null ? (aircraft.Altitude < floor - AltitudeSnapFt ? floor : null) : Math.Max(goal.Value, floor);
        }

        if (aircraft.Targets.AltitudeCeiling is { } ceiling)
        {
            goal = goal is null ? (aircraft.Altitude > ceiling + AltitudeSnapFt ? ceiling : null) : Math.Min(goal.Value, ceiling);
        }

        return goal;
    }

    /// <summary>14 CFR 91.117(a): maximum indicated airspeed below 10,000 ft MSL.</summary>
    private const double SpeedLimitBelow10kKts = 250;

    /// <summary>14 CFR 91.117(c): maximum indicated airspeed in the airspace underlying Class B.</summary>
    private const double SpeedLimitUnderClassBKts = 200;

    /// <summary>
    /// The regulatory speed cap at the aircraft's present position, or <see cref="double.MaxValue"/>
    /// when none applies.
    ///
    /// The two waivers are legally different and must not be collapsed into one flag. The DoD's
    /// authorization (AP/1B chapter 1 §I) relieves 14 CFR 91.117(a) only, and is unlimited inside a
    /// military training route's confines — but 91.117(c)'s 200 kt Class B shelf cap has no military
    /// training route exception, so it survives. 91.117(d) is the opposite shape: it reaches every
    /// paragraph of the section, including (c), but only up to the aircraft's minimum safe speed.
    ///
    /// At or above 10,000 ft the 250 kt cap leads a descent below it, so the aircraft crosses 10,000 ft at the cap rather
    /// than slowing after it (<see cref="DescentSpeedLimitLead"/>).
    ///
    /// Below it, 91.117(b)'s 200 kt near a Class C or Class D primary airport (<paramref name="cylinders"/>) caps it as well,
    /// led so an arrival is at the cap on entering (<see cref="TerminalAreaSpeedCapKts"/>). Like (c), the military route
    /// waiver of (a) does not reach it.
    /// </summary>
    public static double RegulatorySpeedLimit(AircraftState aircraft, TerminalSpeedCylinders cylinders)
    {
        if (aircraft.IsOnGround)
        {
            return double.MaxValue;
        }

        if (aircraft.Altitude >= TenThousandFt)
        {
            return ((DescentSpeedLimitLead(aircraft) is { } lead) && lead.Applies) ? lead.CapKts : double.MaxValue;
        }

        bool underShelf = Data.Airspace.AirspaceDatabase.Default.IsUnderClassBShelf(aircraft.Position, aircraft.Altitude);
        double cap = underShelf ? SpeedLimitUnderClassBKts : SpeedLimitBelow10kKts;
        cap = Math.Min(cap, TerminalAreaSpeedCapKts(aircraft, cylinders));

        if (aircraft.MilitaryRoute.SpeedLimitWaived && (cap >= SpeedLimitBelow10kKts))
        {
            return double.MaxValue;
        }

        // 91.117(d): "If the minimum safe airspeed for any particular operation is greater than the
        // maximum speed prescribed in this section, the aircraft may be operated at that minimum
        // speed." That is a floor under the cap, not a removal of it.
        return AircraftPerformance.IsSpeedLimitWaived(aircraft.AircraftType)
            ? Math.Max(cap, AircraftPerformance.MinimumSafeSpeedKts(aircraft.AircraftType))
            : cap;
    }

    /// <summary>14 CFR 91.117(b): maximum indicated airspeed near a Class C or Class D primary airport.</summary>
    private const double SpeedLimitTerminalAreaKts = 200;

    /// <summary>
    /// 14 CFR 91.117(b)'s cap here, or <see cref="double.MaxValue"/> when it does not apply: 200 KIAS inside a cylinder
    /// (<see cref="TerminalSpeedCylinders.Contains"/>), and on the way into one once the lead says so
    /// (<see cref="TerminalAreaLeadApplies"/>), unless SPDN, SMAX or an ATC speed above 200 kt stands
    /// (<see cref="ExemptFromTerminalAreaCap"/>).
    /// </summary>
    private static double TerminalAreaSpeedCapKts(AircraftState aircraft, TerminalSpeedCylinders cylinders)
    {
        if (ExemptFromTerminalAreaCap(aircraft))
        {
            return double.MaxValue;
        }

        LatLon position = aircraft.Position;
        if (cylinders.Contains(position.Lat, position.Lon, aircraft.Altitude) || TerminalAreaLeadApplies(aircraft, cylinders))
        {
            return SpeedLimitTerminalAreaKts;
        }

        return double.MaxValue;
    }

    /// <summary>
    /// True when 91.117(b) does not hold this aircraft: SPDN has lifted the limits, SMAX is in force, or ATC has authorized
    /// more than 200 kt (<see cref="AtcAuthorizesAboveTerminalAreaCap"/>).
    /// </summary>
    private static bool ExemptFromTerminalAreaCap(AircraftState aircraft) =>
        aircraft.Targets.SpeedLimitsLifted || aircraft.Targets.SpeedMaxHeld || AtcAuthorizesAboveTerminalAreaCap(aircraft);

    /// <summary>
    /// True when an ATC speed above 200 kt stands — "unless otherwise authorized or required by ATC" (91.117(b)): an exact
    /// assignment (controller-issued or a scenario preset, "maintain present speed" included), an "or greater" floor, or a
    /// controller's crossing speed above 200 kt still ahead on the route
    /// (<see cref="ControllerCrossingAuthorizesAboveCap"/>).
    /// </summary>
    private static bool AtcAuthorizesAboveTerminalAreaCap(AircraftState aircraft) =>
        ExplicitSpeedAuthorizes(aircraft) || ControllerCrossingAuthorizesAboveCap(aircraft);

    /// <summary>
    /// True when an exact ATC speed assignment above 200 kt stands, "maintain present speed" included, or an "or greater"
    /// floor. An "or less" ceiling authorizes nothing above itself, a Mach (held, or handed over to an IAS:
    /// <see cref="ControlTargets.AssignedSpeedFromMach"/>) is not a speed in knots, and the auto schedule, a published
    /// procedure speed, resume normal speed and delete speed restrictions are not ATC speeds.
    /// </summary>
    private static bool ExplicitSpeedAuthorizes(AircraftState aircraft)
    {
        ControlTargets targets = aircraft.Targets;
        if (!targets.HasExplicitSpeedCommand || (targets.TargetMach is not null) || targets.AssignedSpeedFromMach)
        {
            return false;
        }

        bool exactAbove = (targets.AssignedSpeed is { } assigned) && (assigned > SpeedLimitTerminalAreaKts) && (targets.SpeedCeiling != assigned);
        return exactAbove || (targets.SpeedFloor > SpeedLimitTerminalAreaKts);
    }

    /// <summary>
    /// True when the aircraft's route holds a controller's crossing speed above 200 kt on a fix still ahead (a CFIX speed,
    /// or a DVIA with a speed), which the pilot flies as an exact speed: that is ATC approval to exceed 200. A published
    /// procedure speed is not ATC approval (<see cref="IsControllerSetSpeed"/>). Once the fix is passed its reverts restore
    /// the earlier speed state and the approval ends.
    /// </summary>
    private static bool ControllerCrossingAuthorizesAboveCap(AircraftState aircraft)
    {
        NavigationTarget? fix = Commands.NavigationCommandHandler.EffectiveRoute(aircraft).Find(IsControllerSetSpeed);
        return (fix?.SpeedRestriction is { } crossing) && (crossing.SpeedKts > SpeedLimitTerminalAreaKts);
    }

    /// <summary>
    /// The 91.117(b) lead, shaped like <see cref="DescentSpeedLimitLead"/>: the aircraft is held to 200 kt once the time
    /// until it enters a cylinder (<see cref="SecondsToTerminalAreaEntry"/>) is within 1.1 times the time its type needs to
    /// slow from the speed it would fly uncapped (<see cref="UncappedSpeedKts"/>) to 200.
    /// </summary>
    private static bool TerminalAreaLeadApplies(AircraftState aircraft, TerminalSpeedCylinders cylinders)
    {
        double seconds = SecondsToTerminalAreaEntry(aircraft, cylinders);
        if (double.IsPositiveInfinity(seconds))
        {
            return false;
        }

        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        double slowKts = Math.Max(0, UncappedSpeedKts(aircraft, cat) - SpeedLimitTerminalAreaKts);
        return seconds <= SpeedLimitLeadMargin * slowKts / AircraftPerformance.DecelRate(aircraft.AircraftType, cat);
    }

    /// <summary>
    /// The soonest the aircraft enters any cylinder within reach on its present track and vertical path
    /// (<see cref="SecondsToCylinderEntry"/>), or positive infinity when it enters none.
    /// </summary>
    private static double SecondsToTerminalAreaEntry(AircraftState aircraft, TerminalSpeedCylinders cylinders)
    {
        const double ReachNm = TerminalSpeedCylinders.RadiusNm + TerminalSpeedCylinders.LeadReachNm;
        IReadOnlyList<TerminalSpeedCylinder> all = cylinders.Cylinders;
        double soonest = double.PositiveInfinity;
        for (int i = 0; i < all.Count; i++)
        {
            if (all[i].InBox(aircraft.Position, ReachNm))
            {
                soonest = Math.Min(soonest, SecondsToCylinderEntry(aircraft, all[i], cylinders));
            }
        }

        return soonest;
    }

    /// <summary>How far (NM) past the 4 NM radius a predicted entry point may fall and still count, for rounding.</summary>
    private const double EntryRadiusToleranceNm = 0.05;

    /// <summary>
    /// Seconds until the aircraft is inside <paramref name="cylinder"/>: the later of reaching its 4 NM edge along the
    /// present track (<see cref="SecondsToCylinderEdge"/>) and descending to its top (<see cref="SecondsToCylinderTop"/>).
    /// Infinite when it never gets there, when it would be above the top by the time it reaches the edge, when it would
    /// reach the top only once outside the 4 NM circle, or when the cut
    /// (<see cref="TerminalSpeedCylinders.IsCut"/>) takes the predicted entry point out of the cylinder and the aircraft does
    /// not leave the cut inside it within 120 s (<see cref="SecondsToLeaveCut"/>); the cut where the aircraft is now does not
    /// matter.
    /// </summary>
    private static double SecondsToCylinderEntry(AircraftState aircraft, TerminalSpeedCylinder cylinder, TerminalSpeedCylinders cylinders)
    {
        double seconds = Math.Max(SecondsToCylinderEdge(aircraft, cylinder), SecondsToCylinderTop(aircraft, cylinder));
        if (double.IsPositiveInfinity(seconds))
        {
            return seconds;
        }

        double entryAltitude = AirspaceDatabase.ProjectAltitude(aircraft, seconds);
        if (entryAltitude > cylinder.TopFtMsl + AltitudeSnapFt)
        {
            return double.PositiveInfinity;
        }

        LatLon entry = ProjectAlongTrack(aircraft, seconds);
        if (GeoMath.DistanceNm(entry, cylinder.Centre) > TerminalSpeedCylinders.RadiusNm + EntryRadiusToleranceNm)
        {
            // It reaches the top only after it has left the circle (a descent inside the ring, or across a chord).
            return double.PositiveInfinity;
        }

        return cylinders.IsCut(cylinder, entry, Math.Min(entryAltitude, cylinder.TopFtMsl))
            ? SecondsToLeaveCut(aircraft, cylinder, cylinders, seconds)
            : seconds;
    }

    /// <summary>How far apart (s) <see cref="SecondsToLeaveCut"/> samples the path past a cut entry point.</summary>
    private const double CutExitStepSeconds = 5.0;

    /// <summary>How many samples <see cref="SecondsToLeaveCut"/> takes: 120 s past the cut entry point.</summary>
    private const int CutExitSamples = 24;

    /// <summary>
    /// When the entry point <see cref="SecondsToCylinderEntry"/> predicts at <paramref name="cutEntrySeconds"/> is cut, the
    /// aircraft can still enter by leaving the cut: laterally out of the Class B or C, or by descending below its floor. The
    /// path is sampled every <see cref="CutExitStepSeconds"/> up to 120 s past that point, along the present true track at
    /// the present groundspeed, at the altitude <see cref="AirspaceDatabase.ProjectAltitude"/> projects, for the first
    /// sample inside the circle (within <see cref="EntryRadiusToleranceNm"/>), at or below the top (within
    /// <see cref="AltitudeSnapFt"/>) and not cut. The entry is the sample before it, the last not yet inside and uncut
    /// (<paramref name="cutEntrySeconds"/> itself for the first), so the lead starts up to one step early and never late.
    /// Positive infinity when no sample is.
    /// </summary>
    private static double SecondsToLeaveCut(
        AircraftState aircraft,
        TerminalSpeedCylinder cylinder,
        TerminalSpeedCylinders cylinders,
        double cutEntrySeconds
    )
    {
        for (int i = 1; i <= CutExitSamples; i++)
        {
            double seconds = cutEntrySeconds + (i * CutExitStepSeconds);
            double altitude = AirspaceDatabase.ProjectAltitude(aircraft, seconds);
            LatLon point = ProjectAlongTrack(aircraft, seconds);
            bool inside =
                (altitude <= cylinder.TopFtMsl + AltitudeSnapFt)
                && (GeoMath.DistanceNm(point, cylinder.Centre) <= TerminalSpeedCylinders.RadiusNm + EntryRadiusToleranceNm);
            if (inside && !cylinders.IsCut(cylinder, point, Math.Min(altitude, cylinder.TopFtMsl)))
            {
                return cutEntrySeconds + ((i - 1) * CutExitStepSeconds);
            }
        }

        return double.PositiveInfinity;
    }

    /// <summary>Where the aircraft is <paramref name="seconds"/> from now along its present true track at its present groundspeed.</summary>
    private static LatLon ProjectAlongTrack(AircraftState aircraft, double seconds)
    {
        double travelledNm = Math.Max(0, aircraft.GroundSpeed) * seconds / 3600.0;
        return (travelledNm > 0) ? GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueTrack, travelledNm) : aircraft.Position;
    }

    /// <summary>
    /// Seconds to the cylinder's 4 NM edge at the present groundspeed along the present track
    /// (<see cref="DistanceToCylinderEdgeAlongTrackNm"/>): zero inside it, infinite when the track misses the circle.
    /// </summary>
    private static double SecondsToCylinderEdge(AircraftState aircraft, TerminalSpeedCylinder cylinder)
    {
        double entryNm = DistanceToCylinderEdgeAlongTrackNm(aircraft, cylinder);
        if (entryNm <= 0)
        {
            return 0;
        }

        return (aircraft.GroundSpeed > 0) ? entryNm / (aircraft.GroundSpeed / 3600.0) : double.PositiveInfinity;
    }

    /// <summary>
    /// The distance along the present track to where it crosses the cylinder's 4 NM circle, by the ray–circle crossing:
    /// with R the range to the airport and off the angle between the track and the bearing to it, the track passes
    /// d = R·sin(off) from the airport, and enters at R·cos(off) − √(4² − d²). Zero inside the circle; infinite when the
    /// track points away (off over 90°) or passes outside it (d over 4 NM).
    /// </summary>
    private static double DistanceToCylinderEdgeAlongTrackNm(AircraftState aircraft, TerminalSpeedCylinder cylinder)
    {
        const double Radius = TerminalSpeedCylinders.RadiusNm;
        double rangeNm = GeoMath.DistanceNm(aircraft.Position, cylinder.Centre);
        if (rangeNm <= Radius)
        {
            return 0;
        }

        double bearing = GeoMath.BearingTo(aircraft.Position, cylinder.Centre);
        double offRad = Math.Abs((((((aircraft.TrueTrack.Degrees - bearing) % 360) + 540) % 360) - 180)) * DegToRad;
        double abeamNm = rangeNm * Math.Sin(offRad);
        if ((offRad > Math.PI / 2) || (abeamNm > Radius))
        {
            return double.PositiveInfinity;
        }

        return (rangeNm * Math.Cos(offRad)) - Math.Sqrt((Radius * Radius) - (abeamNm * abeamNm));
    }

    /// <summary>
    /// Seconds down to the cylinder's top at the present vertical rate: zero at or below it, infinite above it when not
    /// descending. A descent cleared to level above the top never gets there: <see cref="SecondsToCylinderEntry"/>'s
    /// projected altitude (<see cref="Data.Airspace.AirspaceDatabase.ProjectAltitude"/>) stops at the cleared altitude.
    /// </summary>
    private static double SecondsToCylinderTop(AircraftState aircraft, TerminalSpeedCylinder cylinder)
    {
        double aboveFt = aircraft.Altitude - cylinder.TopFtMsl;
        if (aboveFt <= 0)
        {
            return 0;
        }

        return (aircraft.VerticalSpeed < 0) ? aboveFt / (-aircraft.VerticalSpeed / 60.0) : double.PositiveInfinity;
    }

    /// <summary>The altitude (ft MSL) 14 CFR 91.117(a)'s 250 kt limit begins below.</summary>
    private const double TenThousandFt = 10_000;

    /// <summary>How much earlier than full deceleration needs the descent band starts slowing the aircraft.</summary>
    private const double SpeedLimitLeadMargin = 1.1;

    /// <summary>
    /// The sim's 2 kt airborne speed snap (<see cref="SpeedSnapKts"/>) over a speed limit: IAS within it counts as at the
    /// limit. A rounding margin of the integration, not a pilot tolerance.
    /// </summary>
    public const double SpeedSnapMarginKts = SpeedSnapKts;

    /// <summary>
    /// The IAS at or below which an aircraft held at 10,000 ft for speed continues its descent: the band's cap
    /// (<see cref="DescentBandCapKts"/>) plus the speed snap (<see cref="SpeedSnapMarginKts"/>), 252 KIAS for a type 91.117(d)
    /// does not waive.
    /// </summary>
    private static double SpeedHoldReleaseKts(AircraftState aircraft) => DescentBandCapKts(aircraft) + SpeedSnapMarginKts;

    /// <summary>
    /// The descent band's state for an aircraft at or above 10,000 ft that is descending below it: the seconds left to
    /// 10,000 ft at <paramref name="RateFpm"/>, the seconds the band leads by (1.1 times the time the type's deceleration
    /// needs to bring the speed it is flying toward down to <paramref name="CapKts"/>), and the cap it holds.
    /// </summary>
    private readonly record struct DescentLead(double SecondsToTenThousand, double LeadSeconds, double RateFpm, double CapKts)
    {
        /// <summary>True once the aircraft is within the lead of 10,000 ft, so the cap holds it.</summary>
        public bool Applies => SecondsToTenThousand <= LeadSeconds;
    }

    /// <summary>
    /// The 250 kt lead above 10,000 ft (14 CFR 91.117(a)): null when the band does not apply
    /// (<see cref="DescentSpeedLimitBandApplies"/>). The speed it slows from is the one the aircraft would fly with no cap
    /// (<see cref="UncappedSpeedKts"/>), so once the band starts it stays on down to 10,000 ft instead of letting the
    /// aircraft speed back up as the IAS falls.
    /// </summary>
    private static DescentLead? DescentSpeedLimitLead(AircraftState aircraft)
    {
        if (!DescentSpeedLimitBandApplies(aircraft))
        {
            return null;
        }

        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        double cap = DescentBandCapKts(aircraft);
        double fromKts = UncappedSpeedKts(aircraft, cat);
        // The hold's rate (UpdateAltitude): toward the cleared altitude before the level-off taper, so one judges both.
        double rateFpm = BaseVerticalRate(aircraft, cat, climbing: false).Rate;
        double aboveFt = aircraft.Altitude - TenThousandFt;
        double seconds = (aboveFt <= 0) ? 0 : ((rateFpm > 0) ? aboveFt / (rateFpm / 60.0) : double.PositiveInfinity);
        double leadSeconds = SpeedLimitLeadMargin * Math.Max(0, fromKts - cap) / AircraftPerformance.DecelRate(aircraft.AircraftType, cat);
        return new DescentLead(seconds, leadSeconds, rateFpm, cap);
    }

    /// <summary>
    /// The speed the aircraft would fly toward with no 91.117 cap: the highest of its IAS, its target (which the cap holds
    /// short rather than retires), a speed floor (which would lift it back once slowed) and the auto schedule's speed
    /// (<see cref="AutoScheduleSpeed"/>, which would set a new target once one at the cap is reached).
    /// </summary>
    private static double UncappedSpeedKts(AircraftState aircraft, AircraftCategory cat)
    {
        double target = Math.Max(aircraft.Targets.TargetSpeed ?? 0, aircraft.Targets.SpeedFloor ?? 0);
        double scheduled = AutoScheduleSpeed(aircraft, cat, EnvelopeSpeedLimit(aircraft)) ?? 0;
        return Math.Max(aircraft.IndicatedAirspeed, Math.Max(target, scheduled));
    }

    /// <summary>
    /// The cap the descent band holds: 250 KIAS, or the type's minimum safe speed where 91.117(d) waives it to that.
    /// </summary>
    private static double DescentBandCapKts(AircraftState aircraft) =>
        AircraftPerformance.IsSpeedLimitWaived(aircraft.AircraftType)
            ? Math.Max(SpeedLimitBelow10kKts, AircraftPerformance.MinimumSafeSpeedKts(aircraft.AircraftType))
            : SpeedLimitBelow10kKts;

    /// <summary>
    /// True when 91.117(a)'s cap leads this aircraft's descent: airborne at or above 10,000 ft, cleared below both 10,000 ft
    /// and its altitude (<see cref="LowestClearedAltitude"/>), not exempt, and with no crossing speed above 250 still to
    /// fly at or above 10,000 ft (<see cref="FastCrossingAtOrAboveTenThousandAhead"/>). The one test both the cap
    /// (<see cref="RegulatorySpeedLimit"/>) and the 10,000 ft hold (<see cref="HoldsAtTenThousandForSpeed"/>) read.
    /// </summary>
    private static bool DescentSpeedLimitBandApplies(AircraftState aircraft)
    {
        if (aircraft.IsOnGround || (aircraft.Altitude < TenThousandFt) || ExemptFromDescentBand(aircraft))
        {
            return false;
        }

        if ((LowestClearedAltitude(aircraft) is not { } lowest) || (lowest >= TenThousandFt) || (lowest >= aircraft.Altitude))
        {
            return false;
        }

        return !FastCrossingAtOrAboveTenThousandAhead(aircraft);
    }

    /// <summary>
    /// The exemptions the 250 kt limit already has: SPDN (<see cref="ControlTargets.SpeedLimitsLifted"/>), SMAX
    /// (<see cref="ControlTargets.SpeedMaxHeld"/>) and the military training route waiver.
    /// </summary>
    private static bool ExemptFromDescentBand(AircraftState aircraft) =>
        aircraft.Targets.SpeedLimitsLifted || aircraft.Targets.SpeedMaxHeld || aircraft.MilitaryRoute.SpeedLimitWaived;

    /// <summary>
    /// The lowest altitude the aircraft is cleared to now: the lower of <see cref="ControlTargets.AssignedAltitude"/> and
    /// <see cref="ControlTargets.TargetAltitude"/>, and on a descend via also its bottom, the "except maintain" altitude
    /// (<see cref="AircraftProcedure.StarViaFloor"/>) or else the lowest altitude bound on the route still ahead. Null when
    /// none is set.
    /// </summary>
    internal static double? LowestClearedAltitude(AircraftState aircraft)
    {
        double? lowest = LowerOf(aircraft.Targets.AssignedAltitude, aircraft.Targets.TargetAltitude);
        if (!aircraft.Procedure.StarViaMode)
        {
            return lowest;
        }

        double? viaBottom = aircraft.Procedure.StarViaFloor ?? LowestRouteAltitudeBound(aircraft);
        return LowerOf(lowest, viaBottom);
    }

    private static double? LowerOf(double? a, double? b) => ((a is { } x) && (b is { } y)) ? Math.Min(x, y) : (a ?? b);

    /// <summary>The lowest altitude bound among the route's restrictions in force (<see cref="AltitudeRestrictionInForce.IsInForce"/>).</summary>
    private static double? LowestRouteAltitudeBound(AircraftState aircraft)
    {
        double? lowest = null;
        foreach (NavigationTarget fix in aircraft.Targets.NavigationRoute)
        {
            if ((fix.AltitudeRestriction is { } restriction) && AltitudeRestrictionInForce.IsInForce(aircraft, restriction))
            {
                lowest = LowerOf(lowest, LowerAltitudeBoundFt(restriction));
            }
        }

        return lowest;
    }

    /// <summary>
    /// The lower altitude of a crossing restriction: the altitude of an at, at-or-above or at-or-below restriction, and
    /// the lower bound of a between. Null for none, or any other kind.
    /// </summary>
    private static double? LowerAltitudeBoundFt(CifpAltitudeRestriction? restriction) =>
        restriction?.Type switch
        {
            CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.AtOrAbove or CifpAltitudeRestrictionType.AtOrBelow =>
                restriction.Altitude1Ft,
            CifpAltitudeRestrictionType.Between => Math.Min(restriction.Altitude1Ft, restriction.Altitude2Ft ?? restriction.Altitude1Ft),
            _ => null,
        };

    /// <summary>
    /// True when the next speed-restricted fix ahead carries a speed above 250 KIAS that must be crossed at or above
    /// 10,000 ft: that crossing wins until the fix is passed. Published speeds deleted by DSR
    /// (<see cref="AircraftProcedure.SpeedRestrictionsDeleted"/>) are skipped, as the planner skips them; a controller's
    /// crossing speed (<see cref="IsControllerSetSpeed"/>) always counts. The fix's altitude must hold the aircraft up
    /// there (<see cref="CrossingFloorFt"/>) and be in force (<see cref="AltitudeRestrictionInForce.IsInForce"/>): a
    /// controller's crossing, or a published one under a via clearance. A published altitude off a via clearance, an "at or below",
    /// or no altitude at all leaves the aircraft free to be below 10,000 ft before the fix, so it does not hold the band off.
    /// </summary>
    private static bool FastCrossingAtOrAboveTenThousandAhead(AircraftState aircraft)
    {
        if ((NextSpeedRestrictedFix(aircraft) is not { } next) || (next.SpeedRestriction!.SpeedKts <= SpeedLimitBelow10kKts))
        {
            return false;
        }

        bool altitudeInForce = (next.AltitudeRestriction is { } r) && AltitudeRestrictionInForce.IsInForce(aircraft, r);
        return altitudeInForce && (CrossingFloorFt(next.AltitudeRestriction) is { } floorFt) && (floorFt >= TenThousandFt);
    }

    /// <summary>The first route fix ahead with a speed restriction the aircraft flies, skipping published ones DSR deleted.</summary>
    private static NavigationTarget? NextSpeedRestrictedFix(AircraftState aircraft)
    {
        bool publishedDeleted = aircraft.Procedure.SpeedRestrictionsDeleted;
        foreach (NavigationTarget fix in aircraft.Targets.NavigationRoute)
        {
            if ((fix.SpeedRestriction is not null) && (!publishedDeleted || IsControllerSetSpeed(fix)))
            {
                return fix;
            }
        }

        return null;
    }

    /// <summary>
    /// The lowest altitude a crossing restriction lets the aircraft be at the fix: an at or at-or-above restriction's
    /// altitude, and the lower bound of a between. Null for an at-or-below (no floor), none, or any other kind.
    /// </summary>
    private static double? CrossingFloorFt(CifpAltitudeRestriction? restriction) =>
        restriction?.Type switch
        {
            CifpAltitudeRestrictionType.At or CifpAltitudeRestrictionType.AtOrAbove => restriction.Altitude1Ft,
            CifpAltitudeRestrictionType.Between => Math.Min(restriction.Altitude1Ft, restriction.Altitude2Ft ?? restriction.Altitude1Ft),
            _ => null,
        };

    /// <summary>Logs the tick the descent band starts holding the aircraft to the cap above 10,000 ft.</summary>
    private static void LogDescentBandStart(AircraftState aircraft, double deltaSeconds)
    {
        if (
            !Log.IsEnabled(LogLevel.Debug)
            || (aircraft.Altitude < TenThousandFt)
            || (DescentSpeedLimitLead(aircraft) is not { } lead)
            || !lead.Applies
        )
        {
            return;
        }

        // The lead does not change while the cap holds the target short, and the time to 10,000 ft falls by a tick's worth.
        if (lead.SecondsToTenThousand + deltaSeconds > lead.LeadSeconds)
        {
            Log.LogDebug(
                "{Callsign}: slowing to {Cap:F0} KIAS for 10,000 ft from {Altitude:F0} ft (IAS {Ias:F1}, {Rate:F0} fpm)",
                aircraft.Callsign,
                lead.CapKts,
                aircraft.Altitude,
                aircraft.IndicatedAirspeed,
                lead.RateFpm
            );
        }
    }

    /// <summary>
    /// The fastest the type may fly where it is: the lower of Vmo and Mmo's IAS equivalent at its altitude
    /// (<see cref="AircraftPerformance.MaxOperatingIasKts"/>), recomputed on every call so a climb past the IAS/Mach
    /// crossover lowers it as the altitude rises. Airborne only, like <see cref="RegulatorySpeedLimit"/>; unlimited on the
    /// ground and for a type whose limit is unknown.
    /// </summary>
    private static double EnvelopeSpeedLimit(AircraftState aircraft)
    {
        if (aircraft.IsOnGround)
        {
            return double.MaxValue;
        }

        return AircraftPerformance.MaxOperatingIasKts(aircraft.AircraftType, aircraft.Altitude) ?? double.MaxValue;
    }

    /// <summary>
    /// The speed limit <see cref="UpdateSpeed"/> holds an aircraft to: the lower of 14 CFR 91.117
    /// (<see cref="RegulatorySpeedLimit"/>) and the type's own maximum (<see cref="EnvelopeSpeedLimit"/>). Both bend an
    /// assignment rather than end it: an aircraft held at either keeps its target and takes it up again where the limit
    /// allows (<see cref="ArriveAtGoal"/>). Unlimited while SPDN has lifted the limits
    /// (<see cref="ControlTargets.SpeedLimitsLifted"/>); the envelope alone while SMAX is in force
    /// (<see cref="ControlTargets.SpeedMaxHeld"/>).
    /// </summary>
    private static double EffectiveSpeedLimit(AircraftState aircraft, TerminalSpeedCylinders cylinders) =>
        aircraft.Targets.SpeedLimitsLifted ? double.MaxValue : SpeedLimitWithin(aircraft, EnvelopeSpeedLimit(aircraft), cylinders);

    /// <summary>
    /// The speed limit under <paramref name="envelopeLimit"/>: 14 CFR 91.117 as well, except while SMAX is in force
    /// (<see cref="ControlTargets.SpeedMaxHeld"/>), which flies the type's maximum past it.
    /// </summary>
    private static double SpeedLimitWithin(AircraftState aircraft, double envelopeLimit, TerminalSpeedCylinders cylinders) =>
        aircraft.Targets.SpeedMaxHeld ? envelopeLimit : Math.Min(RegulatorySpeedLimit(aircraft, cylinders), envelopeLimit);

    /// <summary>
    /// The knots SMAX holds below Vmo: a pilot flies an assigned speed within 10 knots of it (AIM 4-4-12.c; 7110.65 5-7-1.g
    /// NOTE 1), so the maximum forward speed is flown that margin under the redline rather than on it.
    /// </summary>
    private const double SpeedMaxMarginKts = 10;

    /// <summary>
    /// The Mach SMAX holds below Mmo: a pilot flies an assigned Mach within 0.02 of it (AIM 4-4-12.c; 7110.65 5-7-1.g
    /// NOTE 1), so the maximum forward speed is flown that margin under the redline rather than on it.
    /// </summary>
    private const double SpeedMaxMarginMach = 0.02;

    /// <summary>The fraction of a helicopter's Vne SMAX holds it to, the helicopter's margin under its redline.</summary>
    private const double HelicopterSpeedMaxFractionOfVne = 0.9;

    /// <summary>
    /// While SMAX is in force (<see cref="ControlTargets.SpeedMaxHeld"/>) and airborne, holds the type's maximum forward
    /// speed a margin under its redline: Mmo less <see cref="SpeedMaxMarginMach"/> as a Mach hold
    /// (<see cref="ControlTargets.TargetMach"/>, no <see cref="ControlTargets.AssignedSpeed"/>) where that Mach's IAS
    /// equivalent is below Vmo less <see cref="SpeedMaxMarginKts"/>, that IAS as the assigned and target speed elsewhere,
    /// and <see cref="HelicopterSpeedMaxFractionOfVne"/> of Vne for a helicopter. The Vmo is the one at the aircraft's
    /// altitude, led into a lower one ahead (<see cref="SpeedMaxAheadKts"/>). The fields are written only when they change:
    /// at the IAS/Mach crossover, and as a banded type's limit moves with altitude (a step, or each knot along a sloped
    /// band), not on every tick.
    /// </summary>
    internal static void HoldMaximumForwardSpeed(AircraftState aircraft)
    {
        if (!aircraft.Targets.SpeedMaxHeld || aircraft.IsOnGround)
        {
            return;
        }

        double? maxKts = SpeedMaxAheadKts(aircraft);
        double? maxMach = AircraftPerformance.MaxOperatingMach(aircraft.AircraftType) is { } mmo ? Math.Round(mmo - SpeedMaxMarginMach, 2) : null;
        if ((maxMach is { } smaxMach) && ((maxKts is not { } ktsBound) || (WindInterpolator.MachToIas(smaxMach, aircraft.Altitude) < ktsBound)))
        {
            if (aircraft.Targets.TargetMach != smaxMach)
            {
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.LogDebug("{Callsign}: SMAX holds Mach {Mach:F2} at {Altitude:F0} ft", aircraft.Callsign, smaxMach, aircraft.Altitude);
                }
                aircraft.Targets.TargetMach = smaxMach;
                aircraft.Targets.AssignedSpeed = null;
            }

            return;
        }

        if (maxKts is not { } assigned)
        {
            return;
        }

        if ((aircraft.Targets.TargetMach is not null) || (aircraft.Targets.AssignedSpeed != assigned))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("{Callsign}: SMAX holds {Speed:F0} kt at {Altitude:F0} ft", aircraft.Callsign, assigned, aircraft.Altitude);
            }
            aircraft.Targets.TargetMach = null;
            aircraft.Targets.AssignedSpeed = assigned;
            aircraft.Targets.TargetSpeed = assigned;
        }
    }

    /// <summary>
    /// The IAS SMAX holds now: <see cref="SpeedMaxKts"/> at the present altitude, or lower where the aircraft is climbing or
    /// descending into a lower Vmo (a type whose Vmo is banded by altitude): the lowest over the altitude it covers while
    /// slowing to it (<see cref="SpeedMaxLeadAltitudeFt"/>), so it reaches the lower limit already at it. A higher limit
    /// ahead is taken up only once the aircraft is there. Null for a type with no known Vmo.
    /// </summary>
    private static double? SpeedMaxAheadKts(AircraftState aircraft)
    {
        if (SpeedMaxKts(aircraft.AircraftType, aircraft.Altitude) is not { } here)
        {
            return null;
        }

        double leadAltitude = SpeedMaxLeadAltitudeFt(aircraft, here);
        return leadAltitude == aircraft.Altitude ? here : Math.Min(here, SpeedMaxKts(aircraft.AircraftType, leadAltitude) ?? here);
    }

    /// <summary>
    /// The altitude the aircraft reaches, at its present vertical speed, in the time it takes to slow at its decel rate
    /// from <paramref name="hereKts"/> (the SMAX speed at its present altitude) to the SMAX speed at the altitude it is
    /// cleared to, no further than that altitude. Measured from the present SMAX speed rather than the IAS, so the lead does
    /// not shrink as the aircraft slows. The present altitude when it is level or not headed for its cleared altitude. The
    /// Vmo bands rise then fall, so the lowest limit between the present altitude and this one is at one of the two.
    /// </summary>
    private static double SpeedMaxLeadAltitudeFt(AircraftState aircraft, double hereKts)
    {
        double here = aircraft.Altitude;
        double vs = aircraft.VerticalSpeed;
        if ((aircraft.Targets.TargetAltitude is not { } cleared) || ((cleared - here) * vs <= 0))
        {
            return here;
        }

        double slowKts = Math.Max(0, hereKts - (SpeedMaxKts(aircraft.AircraftType, cleared) ?? hereKts));
        if (slowKts <= 0)
        {
            return here;
        }

        AircraftCategory cat = AircraftCategorization.Categorize(aircraft.AircraftType);
        double seconds = slowKts / AircraftPerformance.DecelRate(aircraft.AircraftType, cat);
        double lead = here + (vs / 60.0 * seconds);
        return vs > 0 ? Math.Min(lead, cleared) : Math.Max(lead, cleared);
    }

    /// <summary>Feet below the cleared altitude at which a Mach hold counts as a descent.</summary>
    private const double MachHandOverDescendingMarginFt = 100;

    /// <summary>
    /// The altitude at and below which a Mach hold is handed over to an IAS whatever its Mach's IAS equivalent is: a descent
    /// cleared to end at or above it keeps the Mach.
    /// </summary>
    private const double MachHandOverAltitudeFt = 24_000;

    /// <summary>
    /// Hands a Mach hold over to an IAS (<see cref="IsHandOverMachHold"/>): level at or below FL240
    /// (<see cref="MachHandOverAltitudeFt"/>) at once, and on a descent below it once the descent reaches FL240 or the
    /// Mach's IAS equivalent reaches <see cref="MachHandOverThresholdKts"/>, whichever comes first. The IAS it hands over to
    /// is the Mach's own at that tick, no higher than Vmo less <see cref="SpeedMaxMarginKts"/> (<see cref="MachHandOverKts"/>),
    /// so a high Mach keeps its IAS and a slow one is never sped up. SMAX keeps its own Mach hold
    /// (<see cref="HoldMaximumForwardSpeed"/>), a helicopter is left to the envelope, and a Mach no speed command set (live
    /// traffic) gets a target speed only, never an assigned one. A controller's crossing speed still ahead on the route stays
    /// the assigned speed until its fix: the handover then sets the target speed only.
    /// </summary>
    private static void HandOverMachHold(AircraftState aircraft, AircraftCategory cat)
    {
        if (!IsHandOverMachHold(aircraft, cat) || (aircraft.Targets.TargetMach is not { } mach))
        {
            return;
        }

        double machIas = WindInterpolator.MachToIas(mach, aircraft.Altitude);
        if ((machIas < MachHandOverThresholdKts(aircraft.AircraftType, cat, aircraft.Altitude)) && (aircraft.Altitude > MachHandOverAltitudeFt))
        {
            return;
        }

        double handOverKts = MachHandOverKts(aircraft.AircraftType, mach, aircraft.Altitude);
        LogMachHandedOver(aircraft, mach, handOverKts);
        aircraft.Targets.TargetMach = null;
        aircraft.Targets.TargetSpeed = handOverKts;
        bool controllerCrossingAhead = aircraft.Targets.NavigationRoute.Exists(fix =>
            (fix.SpeedRestriction is not null) && IsControllerSetSpeed(fix)
        );
        if (aircraft.Targets.HasExplicitSpeedCommand && !controllerCrossingAhead)
        {
            aircraft.Targets.AssignedSpeed = handOverKts;
            aircraft.Targets.AssignedSpeedFromMach = true;
        }
    }

    private static void LogMachHandedOver(AircraftState aircraft, double mach, double handOverKts)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "{Callsign}: Mach {Mach:F2} handed over to {Speed:F0} kt at {Altitude:F0} ft",
                aircraft.Callsign,
                mach,
                handOverKts,
                aircraft.Altitude
            );
        }
    }

    /// <summary>
    /// True when <paramref name="aircraft"/> holds a Mach that ATC or live traffic set, on an altitude a handover can end:
    /// airborne, not a helicopter, and either descending toward a cleared altitude below
    /// <see cref="MachHandOverAltitudeFt"/> or at or below it without climbing out of it, a level hold there included.
    /// </summary>
    private static bool IsHandOverMachHold(AircraftState aircraft, AircraftCategory cat) =>
        (aircraft.Targets.TargetMach is not null)
        && !aircraft.Targets.SpeedMaxHeld
        && !aircraft.IsOnGround
        && (cat != AircraftCategory.Helicopter)
        && (AtOrBelowHandOverAltitude(aircraft) || DescendingBelowHandOverAltitude(aircraft));

    /// <summary>
    /// True when <paramref name="aircraft"/> is at or below <see cref="MachHandOverAltitudeFt"/> without climbing out of
    /// it: the Mach is handed over there even level, so the thick air cannot carry it past where the descent ends.
    /// </summary>
    private static bool AtOrBelowHandOverAltitude(AircraftState aircraft) =>
        (aircraft.Altitude <= MachHandOverAltitudeFt)
        && ((aircraft.Targets.TargetAltitude is not { } cleared) || (cleared <= aircraft.Altitude + MachHandOverDescendingMarginFt));

    /// <summary>
    /// True when <paramref name="aircraft"/> descends toward a cleared altitude below
    /// <see cref="MachHandOverAltitudeFt"/>, more than <see cref="MachHandOverDescendingMarginFt"/> below it.
    /// </summary>
    private static bool DescendingBelowHandOverAltitude(AircraftState aircraft) =>
        (aircraft.Targets.TargetAltitude is { } cleared)
        && (cleared < MachHandOverAltitudeFt)
        && (cleared < aircraft.Altitude - MachHandOverDescendingMarginFt);

    /// <summary>
    /// The IAS equivalent a Mach's descent triggers the handover at: Vmo less <see cref="SpeedMaxMarginKts"/> or the
    /// profile's FL100 descent speed, whichever is lower.
    /// </summary>
    private static double MachHandOverThresholdKts(string aircraftType, AircraftCategory cat, double altitudeFt) =>
        Math.Min(SpeedMaxKts(aircraftType, altitudeFt) ?? double.MaxValue, DescentSpeedKts(aircraftType, cat));

    /// <summary>The speed the type's profile is flown at in the descent (its FL100 descent speed), as <c>DescentSpeed</c> reads it.</summary>
    private static double DescentSpeedKts(string aircraftType, AircraftCategory cat) =>
        AircraftProfileDatabase.Get(aircraftType) is { } profile
            ? AircraftPerformance.ResolveSpeed(profile.DescentSpeedFl100, 10_000)
            : CategoryPerformance.DefaultSpeed(cat, 10_000);

    /// <summary>
    /// The IAS a Mach hold is handed over to at <paramref name="altitudeFt"/>: the Mach's own IAS equivalent, no higher than
    /// Vmo less <see cref="SpeedMaxMarginKts"/>.
    /// </summary>
    private static double MachHandOverKts(string aircraftType, double mach, double altitudeFt) =>
        Math.Round(Math.Min(SpeedMaxKts(aircraftType, altitudeFt) ?? double.MaxValue, WindInterpolator.MachToIas(mach, altitudeFt)));

    /// <summary>
    /// The IAS SMAX holds <paramref name="aircraftType"/> to below its IAS/Mach crossover at <paramref name="altitudeFt"/>:
    /// Vmo there (<see cref="AircraftPerformance.VmoAtKts"/>) less <see cref="SpeedMaxMarginKts"/>, or
    /// <see cref="HelicopterSpeedMaxFractionOfVne"/> of Vne for a helicopter, rounded to the knot. Null for a type with no
    /// known Vmo.
    /// </summary>
    private static double? SpeedMaxKts(string aircraftType, double altitudeFt)
    {
        if (AircraftPerformance.VmoAtKts(aircraftType, altitudeFt) is not { } vmo)
        {
            return null;
        }

        bool helicopter = AircraftCategorization.Categorize(aircraftType) == AircraftCategory.Helicopter;
        return Math.Round(helicopter ? vmo * HelicopterSpeedMaxFractionOfVne : vmo - SpeedMaxMarginKts);
    }

    private static void UpdateSpeed(AircraftState aircraft, AircraftCategory cat, double deltaSeconds, TerminalSpeedCylinders cylinders)
    {
        HoldMaximumForwardSpeed(aircraft);
        HandOverMachHold(aircraft, cat);
        bool limitsLifted = aircraft.Targets.SpeedLimitsLifted;
        double envelopeLimit = limitsLifted ? double.MaxValue : EnvelopeSpeedLimit(aircraft);
        double speedLimit = limitsLifted ? double.MaxValue : SpeedLimitWithin(aircraft, envelopeLimit, cylinders);
        LogDescentBandStart(aircraft, deltaSeconds);

        ApplyMachHold(aircraft, speedLimit);
        ApplyBoundsCorrection(aircraft, speedLimit);
        ApplyAutoSpeedSchedule(aircraft, cat, envelopeLimit);

        if (aircraft.Targets.TargetSpeed is not { } target)
        {
            return;
        }

        double goal = ClampSpeedGoal(aircraft, target, speedLimit, out bool heldShortBySpeedLimit);
        StepAirspeedTowardGoal(aircraft, cat, deltaSeconds, goal, heldShortBySpeedLimit);
    }

    /// <summary>
    /// Recomputes the equivalent IAS a Mach hold flies, kept at or under <paramref name="speedLimit"/> so a Mach hold
    /// carried down a descent does not run the IAS past Vmo (or 14 CFR 91.117) as the air thickens.
    /// </summary>
    private static void ApplyMachHold(AircraftState aircraft, double speedLimit)
    {
        // Mach hold: recompute equivalent IAS each tick so the aircraft maintains constant Mach. The limit keeps a Mach
        // hold carried down a descent from running the IAS past Vmo (or 91.117) as the air thickens, unless SPDN has
        // lifted the limits. A descending Mach hold is handed over to an IAS first (HandOverMachHold), so this block
        // holds the Mach only until that handover.
        if (aircraft.Targets.TargetMach is { } targetMach && !aircraft.IsOnGround)
        {
            double machIas = Math.Min(WindInterpolator.MachToIas(targetMach, aircraft.Altitude), speedLimit);
            aircraft.Targets.TargetSpeed = machIas;
        }
    }

    /// <summary>
    /// Creates a target to correct an indicated airspeed that violates a floor, a ceiling, 14 CFR 91.117 or the type's
    /// Vmo/Mmo, when no other source has set one.
    /// </summary>
    private static void ApplyBoundsCorrection(AircraftState aircraft, double speedLimit)
    {
        // Bound enforcement: if IAS violates a floor, a ceiling, 14 CFR 91.117 or the type's Vmo/Mmo, create a target to correct it.
        // While SPDN has lifted the limits, only the floor and the ceiling bind.
        if (aircraft.Targets.TargetSpeed is null)
        {
            aircraft.Targets.TargetSpeed = BoundsCorrectionTarget(aircraft, speedLimit);
        }
    }

    /// <summary>
    /// The indicated airspeed the aircraft is aiming for this tick: the target clamped by the ground conflict limit, the
    /// speed limit (14 CFR 91.117 or the type's Vmo/Mmo) and any active <see cref="ControlTargets.SpeedCeiling"/>.
    /// </summary>
    private static double ClampSpeedGoal(AircraftState aircraft, double target, double speedLimit, out bool heldShortBySpeedLimit)
    {
        double goal = target;

        // Clamp goal to ground conflict limit (ground ops only).
        if (aircraft.IsOnGround && aircraft.Ground.SpeedLimit is { } limit)
        {
            goal = Math.Min(goal, limit);
        }

        // 14 CFR 91.117 (250 KIAS below 10,000 ft MSL; 200 KIAS under a Class B shelf and, by (b), near a Class C or D
        // airport) and the type's Vmo/Mmo. A cap that bites here holds the aircraft short of the speed it was told to fly,
        // which is not the same as reaching it.
        heldShortBySpeedLimit = goal > speedLimit;
        goal = Math.Min(goal, speedLimit);

        // Honor SpeedCeiling continuously, including when a non-procedural source
        // (e.g. auto speed schedule, controller-assigned TargetSpeed before a ceiling
        // was published) has set TargetSpeed above the cap.
        if (aircraft.Targets.SpeedCeiling is { } activeCeiling)
        {
            goal = Math.Min(goal, activeCeiling);
        }

        return goal;
    }

    /// <summary>
    /// Steps the indicated airspeed toward <paramref name="goal"/> by at most one tick of the aircraft's change rate,
    /// snapping onto the goal inside the snap window and retiring the target on arrival.
    /// </summary>
    private static void StepAirspeedTowardGoal(
        AircraftState aircraft,
        AircraftCategory cat,
        double deltaSeconds,
        double goal,
        bool heldShortBySpeedLimit
    )
    {
        // IAS is the primary airspeed; TargetSpeed is an IAS command.
        double current = aircraft.IndicatedAirspeed;
        double diff = goal - current;

        bool accelerating = diff > 0;
        double rate = SpeedChangeRate(aircraft, cat, accelerating);
        double maxChange = rate * deltaSeconds;

        // Snap window. Airborne it is a fixed rounding nicety (2 kt is a fraction of a second of jet
        // acceleration). On the ground it is one sub-tick of change: at the taxi rates 2 kt is two whole
        // seconds of acceleration, so snapping that far would move the aircraft further in one sub-tick
        // than the integrator ever would. Closing the last sliver early is fine; jumping is not.
        double snapWindow = aircraft.IsOnGround ? maxChange : SpeedSnapKts;

        if (Math.Abs(diff) < snapWindow)
        {
            ArriveAtGoal(aircraft, goal, heldShortBySpeedLimit);
            return;
        }

        double change = Math.Min(Math.Abs(diff), maxChange);

        aircraft.IndicatedAirspeed += accelerating ? change : -change;
    }

    /// <summary>
    /// Auto speed schedule: when no explicit speed target exists and the aircraft is climbing or descending without an
    /// explicit SPD command, set the speed for its altitude band, which gives natural speed transitions through a climb
    /// or descent. Skipped during approach or pattern phases, which manage their own speed. The schedule's speed is
    /// held to <paramref name="envelopeLimit"/>.
    /// </summary>
    private static void ApplyAutoSpeedSchedule(AircraftState aircraft, AircraftCategory cat, double envelopeLimit)
    {
        if ((aircraft.Targets.TargetSpeed is null) && (AutoScheduleSpeed(aircraft, cat, envelopeLimit) is { } scheduled))
        {
            if (Math.Abs(aircraft.IndicatedAirspeed - scheduled) > SpeedSnapKts)
            {
                aircraft.Targets.TargetSpeed = scheduled;
            }
        }
    }

    /// <summary>
    /// The speed the auto schedule (<see cref="ApplyAutoSpeedSchedule"/>) flies the aircraft at here, or null when the
    /// schedule does not run: on the ground, under an explicit SPD command, in an approach or a phase that manages speed,
    /// level at its target altitude, or level before its top of descent (<see cref="IsHoldingForTopOfDescent"/>).
    /// </summary>
    private static double? AutoScheduleSpeed(AircraftState aircraft, AircraftCategory cat, double envelopeLimit)
    {
        if (
            aircraft.IsOnGround
            || aircraft.Targets.HasExplicitSpeedCommand
            || aircraft.Phases?.ActiveApproach is not null
            || aircraft.Phases?.CurrentPhase?.ManagesSpeed == true
            || IsLevelForSchedule(aircraft)
        )
        {
            return null;
        }

        double defaultSpeed = AircraftPerformance.DefaultSpeed(aircraft.AircraftType, cat, aircraft.Altitude, aircraft.Targets.TargetAltitude);

        // Honor an active speed ceiling so the auto schedule cannot accelerate
        // past a procedural last-published-speed memory or other capped speed.
        if (aircraft.Targets.SpeedCeiling is { } scheduleCeiling)
        {
            defaultSpeed = Math.Min(defaultSpeed, scheduleCeiling);
        }

        // Nor past what the type can fly here, so the schedule never sets a target the cap would then hold short of.
        return Math.Min(defaultSpeed, envelopeLimit);
    }

    /// <summary>
    /// Whether the aircraft is level for the auto speed schedule: no target altitude, one within
    /// <see cref="AltitudeSnapFt"/>, or a level hold before its top of descent (<see cref="IsHoldingForTopOfDescent"/>).
    /// </summary>
    private static bool IsLevelForSchedule(AircraftState aircraft) =>
        (aircraft.Targets.TargetAltitude is not { } targetFt)
        || (Math.Abs(aircraft.Altitude - targetFt) <= AltitudeSnapFt)
        || IsHoldingForTopOfDescent(aircraft);

    /// <summary>
    /// Whether the aircraft is held level for its top of descent: a planner's level hold
    /// (<see cref="ControlTargets.PlannedVerticalRate"/> 0) toward a target altitude more than <see cref="AltitudeSnapFt"/>
    /// below it, a descend via's or a controller crossing's. Level before the top of descent the present speed holds.
    /// </summary>
    private static bool IsHoldingForTopOfDescent(AircraftState aircraft) =>
        (aircraft.Targets.PlannedVerticalRate == 0)
        && (aircraft.Targets.TargetAltitude is { } targetFt)
        && (targetFt < aircraft.Altitude - AltitudeSnapFt);

    /// <summary>
    /// The speed target that corrects a bound the aircraft is violating, or null when it is within all of them.
    /// Ordered: a <see cref="ControlTargets.SpeedFloor"/> it is under, a <see cref="ControlTargets.SpeedCeiling"/> it is
    /// over, then the speed limit itself (<see cref="EffectiveSpeedLimit"/>: the lower of 14 CFR 91.117 and the type's
    /// Vmo/Mmo). Both upper arms tolerate <see cref="SpeedSnapKts"/>: a ceiling or the limit mints only past its bound by
    /// more than the snap, and the target it mints is the unsnapped bound: IAS within the snap of a bound counts as at it,
    /// the same 2 kt the speed update snaps a goal within. The floor arm carries no such tolerance.
    ///
    /// The limit arm is what makes the cap bite on a standing speed rather than only on an assignment: a pilot
    /// complies with 91.117 without being told to (7110.65 §5-7-2 NOTE 1; AIM 4-4-12.i), so an aircraft that comes under
    /// a Class B shelf faster than 200 kt with nothing left to fly to slows to it, and one past its Vmo/Mmo slows to that.
    /// A floor above the cap does not hold the aircraft up there — 91.117 and the type's own maximum outrank an ATC
    /// "or greater", which is the same clamp <paramref name="speedLimit"/> already puts on the floor. When an exact
    /// assignment stands behind the cap, the limit arm targets the assignment rather than the cap, which is what lets the
    /// aircraft take it back where the cap no longer applies (<see cref="HoldsAssignedSpeedBehindTheLimit"/>). On the ground the
    /// cap does not apply at all; the ground-conflict <see cref="AircraftGroundOps.SpeedLimit"/> governs there.
    /// </summary>
    public static double? BoundsCorrectionTarget(AircraftState aircraft, double speedLimit)
    {
        double effectiveFloor = Math.Min(aircraft.Targets.SpeedFloor ?? 0, speedLimit);
        double effectiveCeiling = Math.Min(aircraft.Targets.SpeedCeiling ?? double.MaxValue, speedLimit);

        if ((aircraft.Targets.SpeedFloor is not null) && (aircraft.IndicatedAirspeed < effectiveFloor))
        {
            return effectiveFloor;
        }

        if ((aircraft.Targets.SpeedCeiling is not null) && (aircraft.IndicatedAirspeed > effectiveCeiling + SpeedSnapKts))
        {
            return effectiveCeiling;
        }

        if (!aircraft.IsOnGround && (aircraft.IndicatedAirspeed > speedLimit + SpeedSnapKts))
        {
            return HoldsAssignedSpeedBehindTheLimit(aircraft) ? aircraft.Targets.AssignedSpeed : speedLimit;
        }

        return null;
    }

    /// <summary>
    /// True when an exact ATC assignment stands behind the speed limit that is holding <paramref name="aircraft"/> short,
    /// so the limit branch of <see cref="BoundsCorrectionTarget"/> targets the assignment instead of the cap: the pilot
    /// flies the cap, the assignment stays on the books, and the aircraft takes it back as the cap allows (7110.65
    /// §5-7-2.a NOTE 1, §5-7-4; AIM 4-4-12.f.1).
    ///
    /// The bound forms <c>SPD n+</c>/<c>SPD n-</c> hold a floor or a ceiling rather than a speed to fly, so neither is
    /// resumed as an assignment; SMAX holds its own target behind the same cap; and a Mach hold's target is its Mach,
    /// resolved to an IAS each tick. <see cref="ControlTargets.HasExplicitSpeedCommand"/> is the test rather than
    /// <see cref="ControlTargets.SpeedCommandIsControllerIssued"/> because a scenario preset is an ATC assignment to the
    /// pilot too.
    /// </summary>
    private static bool HoldsAssignedSpeedBehindTheLimit(AircraftState aircraft) =>
        aircraft.Targets.HasExplicitSpeedCommand
        && (aircraft.Targets.AssignedSpeed is { } assigned)
        && (aircraft.Targets.TargetMach is null)
        && !aircraft.Targets.SpeedMaxHeld
        && (aircraft.Targets.SpeedFloor != assigned)
        // Never decides alone: a standing ceiling takes the ceiling arm first, and a phase clearing it ends the assignment (`EndBoundWithTheAssignment`).
        && (aircraft.Targets.SpeedCeiling != assigned);

    /// <summary>
    /// IAS snaps onto the integration goal, and the target that asked for it is retired — unless the speed limit (14 CFR
    /// 91.117 or the type's Vmo/Mmo) is what stopped the aircraft short of that target, in which case the assignment
    /// stands and the aircraft takes it up again where the cap no longer applies. The regulatory cap bends a speed assignment rather than cancelling it: the pilot
    /// complies with 91.117 "without notification" (7110.65 §5-7-2.a NOTE 1), even "resume normal speed" "does not relieve
    /// the pilot of those speed restrictions which are applicable to 14 CFR section 91.117" (AIM 4-4-12.f.1), and only
    /// ATC terminates a speed adjustment (§5-7-4). Retiring the target at the cap would strand the aircraft there
    /// wherever a phase with <c>ManagesSpeed</c> suppresses the auto schedule that would otherwise pick the speed back up.
    ///
    /// Only the speed limit (<see cref="EffectiveSpeedLimit"/>) defers the retirement, and it defers it whichever clamp the
    /// aircraft actually settles on: a <see cref="ControlTargets.SpeedCeiling"/> below the cap holds it lower still, and
    /// the assignment stands behind both until ATC ends it. A target at or under the speed limit is retired on arrival as it always was, whether
    /// the aircraft reached the target itself or a <see cref="ControlTargets.SpeedCeiling"/> or the ground-conflict
    /// <see cref="AircraftGroundOps.SpeedLimit"/> stopped it there — those two are the last word on what this aircraft
    /// flies where it is, and neither is a rule the aircraft stops obeying by flying somewhere else.
    ///
    /// The type's own Vmo/Mmo cap (<see cref="EnvelopeSpeedLimit"/>) defers the retirement the same way: an assignment
    /// accepted low down and capped at Mmo's IAS equivalent through a climb stands, and is flown again on the way down.
    /// </summary>
    private static void ArriveAtGoal(AircraftState aircraft, double goal, bool heldShortBySpeedLimit)
    {
        aircraft.IndicatedAirspeed = goal;
        if (!heldShortBySpeedLimit)
        {
            aircraft.Targets.TargetSpeed = null;
        }
    }

    /// <summary>
    /// True when the aircraft is flying the clamped speed its speed limit allows it here (<see cref="EffectiveSpeedLimit"/>:
    /// 14 CFR 91.117 or the type's Vmo/Mmo, whichever is lower) and carrying an assignment above that — the state
    /// <see cref="ArriveAtGoal"/> leaves it in. The assignment has gone as far as it can go where the
    /// aircraft is, which is what a chained <c>SPD</c> needs to count as finished (<see cref="UpdateBlockCompletion"/>):
    /// the target no longer nulls at the cap, so completion cannot be read off a null target alone.
    ///
    /// The settled test is against the goal the clamps actually produce, the lower of the cap and an active
    /// <see cref="ControlTargets.SpeedCeiling"/>, and not against the assignment: an aircraft given 210 under a 200 kt
    /// shelf while flying 250 is still carrying out the reduction, and a chain behind it waits for the aircraft to get
    /// there just as it would for an uncapped one.
    ///
    /// An assignment held at the type's Vmo/Mmo counts as finished the same way as one held at 91.117. While SPDN has
    /// lifted the limits (<see cref="ControlTargets.SpeedLimitsLifted"/>) nothing holds the aircraft, so this is false.
    /// </summary>
    public static bool IsSpeedAssignmentHeldAtSpeedLimit(AircraftState aircraft, TerminalSpeedCylinders cylinders)
    {
        if (aircraft.Targets.TargetSpeed is not { } target)
        {
            return false;
        }

        double speedLimit = EffectiveSpeedLimit(aircraft, cylinders);
        if (target <= speedLimit)
        {
            return false;
        }

        double clampedGoal = Math.Min(speedLimit, aircraft.Targets.SpeedCeiling ?? double.MaxValue);
        return Math.Abs(aircraft.IndicatedAirspeed - clampedGoal) <= SpeedSnapKts;
    }

    /// <summary>
    /// Rate (kts/sec) at which <see cref="UpdateSpeed"/> drives IAS toward the target. Split by frame: on
    /// the ground the aircraft is on wheels at taxi power, so it uses the category's taxi accel/brake rates
    /// (<see cref="CategoryPerformance.TaxiAccelRate"/> / <see cref="CategoryPerformance.TaxiDecelRate"/>);
    /// airborne it uses the type's flight-envelope rates. Physics is the only integrator of ground speed —
    /// ground phases and <see cref="Phases.Ground.GroundNavigator"/> publish
    /// <see cref="ControlTargets.TargetSpeed"/> and let this rate close the gap.
    /// A phase that needs a specific braking rate (a firm rollout stop, an expedited runway exit) publishes
    /// <see cref="ControlTargets.DesiredDecelRate"/>, and one that needs a specific acceleration (a tug move,
    /// which picks up speed at the towbar rate rather than the aircraft's own) publishes
    /// <see cref="ControlTargets.DesiredAccelRate"/>; null falls back to the category default on either branch.
    /// </summary>
    private static double SpeedChangeRate(AircraftState aircraft, AircraftCategory cat, bool accelerating)
    {
        if (aircraft.IsOnGround)
        {
            return accelerating
                ? (aircraft.Targets.DesiredAccelRate ?? CategoryPerformance.TaxiAccelRate(cat))
                : (aircraft.Targets.DesiredDecelRate ?? CategoryPerformance.TaxiDecelRate(cat));
        }

        return accelerating
            ? (aircraft.Targets.DesiredAccelRate ?? AircraftPerformance.AccelRate(aircraft.AircraftType, cat))
            : (aircraft.Targets.DesiredDecelRate ?? AircraftPerformance.DecelRate(aircraft.AircraftType, cat));
    }

    private static void UpdatePosition(
        AircraftState aircraft,
        double deltaSeconds,
        WeatherProfile? weather,
        double simTimeSeconds,
        double windPhaseSeconds
    )
    {
        LatLon pos = aircraft.Position;
        double latRad = pos.Lat * DegToRad;

        // Cache wind on the ground too: motion there is wheel-driven (track = heading, no
        // vector sum), but the takeoff roll's rotation gate and the touchdown frame flip
        // read AircraftState.HeadwindKts from this cache. On the ground the wind is the
        // METAR surface layer (the layers without a position); airborne it is sampled at
        // the aircraft's position, from the GFS grid's column there when the weather carries one.
        aircraft.WindComponents = aircraft.IsOnGround
            ? WindInterpolator.GetWindComponents(weather, aircraft.Altitude, simTimeSeconds, windPhaseSeconds)
            : WindInterpolator.GetWindComponents(
                weather,
                new WindSamplePoint(pos, aircraft.Declination),
                aircraft.Altitude,
                simTimeSeconds,
                windPhaseSeconds
            );

        if (aircraft.IsOnGround)
        {
            // Enforce ground conflict speed limit before computing displacement.
            double iasBeforeLimit = aircraft.IndicatedAirspeed;
            if (aircraft.Ground.SpeedLimit is { } limit && aircraft.IndicatedAirspeed > limit)
            {
                aircraft.IndicatedAirspeed = limit;
            }

            double speedNmPerSec = aircraft.IndicatedAirspeed / 3600.0;
            double moveDir = aircraft.Ground.PushbackTrueHeading?.Degrees ?? aircraft.TrueHeading.Degrees;
            double headingRad = moveDir * DegToRad;

            double dLat = speedNmPerSec * deltaSeconds * Math.Cos(headingRad) / NmPerDegLat;
            double dLon = speedNmPerSec * deltaSeconds * Math.Sin(headingRad) / (NmPerDegLat * Math.Cos(latRad));
            aircraft.Position = new LatLon(pos.Lat + dLat, pos.Lon + dLon);

            // On the ground: Track follows Heading directly (GS is derived from IAS).
            aircraft.TrueTrack = aircraft.TrueHeading;

            if ((aircraft.Ground.SpeedLimit is { } activeLimit) && Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[Ground.Limit] t={Time:F2} {Callsign}: phase={Phase}, ias {Before:F2}->{After:F2}kt, limit={Limit:F2}kt, moved {MovedFt:F2}ft in {Delta:F2}s",
                    simTimeSeconds,
                    aircraft.Callsign,
                    aircraft.Phases?.CurrentPhase?.Name ?? "(none)",
                    iasBeforeLimit,
                    aircraft.IndicatedAirspeed,
                    activeLimit,
                    speedNmPerSec * deltaSeconds * GeoMath.FeetPerNm,
                    deltaSeconds
                );
            }
        }
        else
        {
            // Airborne: derive ground speed vector from TAS + wind.
            double tasKts = WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
            double headingRad = aircraft.TrueHeading.Degrees * DegToRad;

            // Ground speed vector (knots, N/E components).
            double gsNKts = tasKts * Math.Cos(headingRad) + aircraft.WindComponents.N;
            double gsEKts = tasKts * Math.Sin(headingRad) + aircraft.WindComponents.E;

            double trackDeg = Math.Atan2(gsEKts, gsNKts) * (180.0 / Math.PI);
            if (trackDeg < 0)
            {
                trackDeg += 360.0;
            }

            aircraft.TrueTrack = new TrueHeading(trackDeg);

            // Displace using the full ground speed vector.
            double dLat = (gsNKts / 3600.0) * deltaSeconds / NmPerDegLat;
            double dLon = (gsEKts / 3600.0) * deltaSeconds / (NmPerDegLat * Math.Cos(latRad));
            aircraft.Position = new LatLon(pos.Lat + dLat, pos.Lon + dLon);
        }
    }

    /// <summary>
    /// How many transmissions a queue scan tracks on the stack; a queue with more unpassed blocks than this
    /// (<see cref="ChainScanCapacity"/>) tracks them in a heap array for that call.
    /// </summary>
    internal const int MaxStackChains = 32;

    /// <summary>
    /// The size of a queue scan's per-transmission state: the queue's unpassed blocks, which bound its live transmissions.
    /// The queue trims its passed leading blocks each tick (<see cref="CommandQueue.TrimPassedPrefix"/>), and a passed block
    /// behind an unpassed one belongs to no live chain either, so neither pushes a scan onto the heap.
    /// </summary>
    internal static int ChainScanCapacity(CommandQueue queue)
    {
        int count = 0;
        foreach (CommandBlock block in queue.Blocks)
        {
            if (!block.IsPassed)
            {
                count++;
            }
        }

        return count;
    }

    private static void UpdateCommandQueue(
        AircraftState aircraft,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup,
        TerminalSpeedCylinders cylinders
    )
    {
        CommandQueue queue = aircraft.Queue;

        // Drop the blocks the queue advanced past on an earlier tick, before the completeness test (a queue whose every
        // block has passed still trims), so a long chain's applied prefix does not accumulate in every snapshot.
        queue.TrimPassedPrefix();
        if (queue.IsComplete)
        {
            return;
        }

        DiscardMissedTriggerBlocks(aircraft);

        // Each transmission's blocks (a chain) advance on their own. The scan state is per call and lives on the stack:
        // a block's apply can re-enter and change the queue, so it is never shared between calls.
        int capacity = ChainScanCapacity(queue);
        Span<int> keys = capacity <= MaxStackChains ? stackalloc int[MaxStackChains] : new int[capacity];
        Span<byte> states = capacity <= MaxStackChains ? stackalloc byte[MaxStackChains] : new byte[capacity];
        var scan = new ChainScan(keys, states, queue.FrontierKeys(keys));

        // During active phases, the phase system owns control targets. The full
        // command queue logic (block advancement, untriggered block application) is
        // skipped, but triggered blocks still need to be watched. This lets commands
        // such as "SPD 210 UNTIL 10" fire their ATFN/RNS block during approach
        // phases, while fix and ground triggers can still fire via their event
        // callbacks. Exception: while the aircraft idles in a terminal command-waiting
        // phase (Phase.IsIdleAwaitingCommands), untriggered blocks advance too — the
        // phase never completes on its own, so the queue is the only source of progress.
        if (aircraft.Phases?.CurrentPhase is { } activePhase)
        {
            CompleteGroundedAltitudeCommands(aircraft);
            if (activePhase.IsIdleAwaitingCommands)
            {
                AdvanceQueueWhileIdle(aircraft, scan, deltaSeconds, aircraftLookup);
            }
            else
            {
                ScanTriggeredBlocks(aircraft, scan, deltaSeconds, aircraftLookup, skipFrontiers: false);
            }
            return;
        }

        // No phase: step each chain's frontier, then one triggered-block scan in queue order that skips the frontiers
        // (each block is visited at most once per call, so a counting WAIT is never counted twice).
        if (StepFrontiers(aircraft, scan, deltaSeconds, aircraftLookup, cylinders))
        {
            ScanTriggeredBlocks(aircraft, scan, deltaSeconds, aircraftLookup, skipFrontiers: true);
        }
    }

    /// <summary>
    /// The first pass with no phase active: steps each chain's frontier, in frontier order, and seeds the chain's scan state
    /// from the result. Returns false when the tick's queue work ends here: an apply failed (the queue changed under the
    /// scan) or a block installed a phase.
    /// </summary>
    private static bool StepFrontiers(
        AircraftState aircraft,
        ChainScan scan,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup,
        TerminalSpeedCylinders cylinders
    )
    {
        for (int k = 0; k < scan.Count; k++)
        {
            int key = scan.KeyAt(k);
            FrontierStep step = StepChainFrontier(aircraft, key, deltaSeconds, aircraftLookup, cylinders);
            if ((step == FrontierStep.StopTick) || (aircraft.Phases?.CurrentPhase is not null))
            {
                return false;
            }

            scan.Set(key, SeedState(step));
        }

        return true;
    }

    private static ChainState SeedState(FrontierStep step) =>
        step switch
        {
            FrontierStep.Lookahead => ChainState.Open,
            FrontierStep.Latch => ChainState.Holding,
            _ => ChainState.Blocked,
        };

    /// <summary>
    /// One chain's frontier step: the chain's first block not passed is checked for completion (and passed when ready to
    /// advance) or, when unapplied, for its trigger and applied. At most one block is passed per call.
    /// </summary>
    private static FrontierStep StepChainFrontier(
        AircraftState aircraft,
        int key,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup,
        TerminalSpeedCylinders cylinders
    )
    {
        CommandQueue queue = aircraft.Queue;
        CommandBlock? block = queue.FrontierOf(key);
        if (block is null)
        {
            return FrontierStep.Done;
        }

        if (block.IsApplied)
        {
            UpdateBlockCompletion(aircraft, block, deltaSeconds, cylinders);
            if (!block.ReadyToAdvance)
            {
                // Lookahead: the chain's following conditional blocks may fire while this block is still running. This
                // allows "DCT A B C; AT B CM 014", "CM 100; LV 050 FH 270", and "SPD 210; ATFN 10 RNS" to fire on their
                // trigger without waiting for the current lateral, altitude, or speed target to complete.
                return FrontierStep.Lookahead;
            }

            block.IsPassed = true;
            block = queue.FrontierOf(key);
            if (block is null || block.IsApplied)
            {
                return FrontierStep.Done;
            }
        }

        return StepUnappliedFrontier(aircraft, block, deltaSeconds, aircraftLookup);
    }

    /// <summary>
    /// An unapplied frontier: an unmet trigger holds the chain (no lookahead); otherwise the block applies. A triggered
    /// WAIT holds its payload until its countdown elapses, and the chain's following triggered blocks latch meanwhile so a
    /// ReachFix trigger survives the aircraft flying past the fix during the countdown. A Failed apply has already
    /// discarded the chain remainder and stops the tick; a Deferred one waits for its departure's release, unapplied.
    /// </summary>
    private static FrontierStep StepUnappliedFrontier(
        AircraftState aircraft,
        CommandBlock block,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup
    )
    {
        if ((block.Trigger is not null) && !LatchTrigger(aircraft, block, deltaSeconds, aircraftLookup))
        {
            return FrontierStep.Done;
        }

        return ApplyOrCountdownWait(aircraft, block, deltaSeconds) switch
        {
            BlockApplyOutcome.WaitCounting => FrontierStep.Latch,
            BlockApplyOutcome.Failed => FrontierStep.StopTick,
            _ => FrontierStep.Done,
        };
    }

    /// <summary>
    /// Latches a triggered block's trigger: once met it stays met, so a post-trigger WAIT (and any later block held behind
    /// it) survives the aircraft flying past the fix (a ReachFix check would otherwise flip back to false and orphan the
    /// block). Returns true when the trigger is met.
    /// </summary>
    private static bool LatchTrigger(AircraftState aircraft, CommandBlock block, double deltaSeconds, Func<string, AircraftState?>? aircraftLookup)
    {
        if (block.TriggerMet)
        {
            return true;
        }

        block.TriggerMet = IsTriggerMet(aircraft, block, deltaSeconds, aircraftLookup);
        if (!block.TriggerMet)
        {
            TrackFrdMiss(aircraft, block);
            return false;
        }

        if (block.Trigger?.Type is BlockTriggerType.OnHandoff)
        {
            aircraft.Track.HandoffAccepted = false;
        }

        return true;
    }

    /// <summary>
    /// Applies ready conditional blocks, in queue order, per chain: each chain's contiguous triggered run fires, and the
    /// chain stops at its first unapplied untriggered block so ordinary semicolon sequencing is preserved; other chains
    /// carry on. With <paramref name="skipFrontiers"/> each chain's frontier is left to the frontier step that already
    /// visited it this call.
    /// </summary>
    private static void ScanTriggeredBlocks(
        AircraftState aircraft,
        ChainScan scan,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup,
        bool skipFrontiers
    )
    {
        List<CommandBlock> blocks = aircraft.Queue.Blocks;
        for (int i = 0; i < blocks.Count; i++)
        {
            CommandBlock block = blocks[i];
            if (
                scan.Visits(block, skipFrontiers)
                && (ScanTriggeredBlock(aircraft, block, scan, deltaSeconds, aircraftLookup) == BlockApplyOutcome.Failed)
            )
            {
                // Chain remainder already discarded; the queue list mutated under this loop — stop scanning for the tick
                // (latched triggers re-fire next sub-tick).
                return;
            }
        }
    }

    /// <summary>
    /// One block of <see cref="ScanTriggeredBlocks"/>. An untriggered block ends its chain's scan. Once a preceding
    /// triggered WAIT of the chain is still counting down, the chain's following blocks are held too (a semicolon
    /// sequences them after the wait's payload); their trigger stays latched so they apply once the wait clears. A Deferred
    /// block waits for its departure's release, trigger latched, and is skipped like an unmet trigger. Null when nothing
    /// was applied.
    /// </summary>
    private static BlockApplyOutcome? ScanTriggeredBlock(
        AircraftState aircraft,
        CommandBlock block,
        ChainScan scan,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup
    )
    {
        int key = block.TransmissionId;
        if (block.Trigger is null)
        {
            scan.Set(key, ChainState.Blocked);
            return null;
        }

        if (!LatchTrigger(aircraft, block, deltaSeconds, aircraftLookup) || (scan.Get(key) == ChainState.Holding))
        {
            return null;
        }

        BlockApplyOutcome outcome = ApplyOrCountdownWait(aircraft, block, deltaSeconds);
        if (outcome == BlockApplyOutcome.WaitCounting)
        {
            scan.Set(key, ChainState.Holding);
        }

        return outcome;
    }

    /// <summary>
    /// Queue advancement while the aircraft sits in a terminal command-waiting phase
    /// (<see cref="Phase.IsIdleAwaitingCommands"/>), per chain. Triggered blocks are handled like
    /// <see cref="ScanTriggeredBlocks"/>; additionally, untriggered blocks are applied in strict semicolon order — an
    /// idle phase never completes on its own, so without this the blocks queued behind PUSH / TAXI-to-hold-short strand
    /// forever (issue #407). An untriggered block never leapfrogs an earlier unfired block of its chain, is held while a
    /// non-transparent command before its first phase-clearing command is Rejected by the idle phase (it stays queued and
    /// visible; the pre-check stops at the first phase-clearing command), counts a WAIT down before firing its payload, and
    /// stops the scan the moment an applied block leaves the idle phase. A chain that waits never holds another chain.
    /// </summary>
    private static void AdvanceQueueWhileIdle(
        AircraftState aircraft,
        ChainScan scan,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup
    )
    {
        List<CommandBlock> blocks = aircraft.Queue.Blocks;
        for (int i = 0; i < blocks.Count; i++)
        {
            CommandBlock block = blocks[i];
            if (!scan.Visits(block, skipFrontier: false))
            {
                continue;
            }

            IdleApply outcome = block.Trigger is not null
                ? AdvanceIdleTriggeredBlock(aircraft, block, scan, deltaSeconds, aircraftLookup)
                : AdvanceIdleUntriggeredBlock(aircraft, block, scan, deltaSeconds);
            if (outcome == IdleApply.StopScan)
            {
                return;
            }
        }
    }

    /// <summary>
    /// A triggered block of the idle scan: an unmet trigger is skipped (later triggered blocks of its chain may still fire
    /// out of order) but pins the chain's frontier so no untriggered block behind it jumps the sequence; a block waiting
    /// for its departure's release does the same. A Failed apply has already discarded the chain remainder and stops the
    /// scan of the mutated queue.
    /// </summary>
    private static IdleApply AdvanceIdleTriggeredBlock(
        AircraftState aircraft,
        CommandBlock block,
        ChainScan scan,
        double deltaSeconds,
        Func<string, AircraftState?>? aircraftLookup
    )
    {
        int key = block.TransmissionId;
        if (!LatchTrigger(aircraft, block, deltaSeconds, aircraftLookup))
        {
            scan.Break(key);
            return IdleApply.ChainWaits;
        }

        if (scan.Get(key) == ChainState.Holding)
        {
            return IdleApply.ChainWaits;
        }

        switch (ApplyOrCountdownWait(aircraft, block, deltaSeconds))
        {
            case BlockApplyOutcome.Failed:
                return IdleApply.StopScan;
            case BlockApplyOutcome.Deferred:
                scan.Break(key);
                return IdleApply.ChainWaits;
            case BlockApplyOutcome.WaitCounting:
                scan.Set(key, ChainState.Holding);
                return IdleApply.ChainWaits;
            default:
                return IdleApply.Applied;
        }
    }

    /// <summary>
    /// An untriggered block of the idle scan: applied unless its chain's frontier is pinned or held, or the idle phase
    /// does not take it; a block that cannot apply ends its chain's scan.
    /// </summary>
    private static IdleApply AdvanceIdleUntriggeredBlock(AircraftState aircraft, CommandBlock block, ChainScan scan, double deltaSeconds)
    {
        int key = block.TransmissionId;
        IdleApply outcome = scan.Get(key) is ChainState.Open ? TryApplyIdleUntriggeredBlock(aircraft, block, deltaSeconds) : IdleApply.ChainWaits;
        if (outcome == IdleApply.ChainWaits)
        {
            scan.Set(key, ChainState.Blocked);
        }

        return outcome;
    }

    /// <summary>
    /// Applies one untriggered block while the aircraft idles. Returns <see cref="IdleApply.StopScan"/> when the aircraft
    /// left its idle phase (an earlier applied block installed a new one) or the apply failed (the chain remainder is
    /// already discarded), and <see cref="IdleApply.ChainWaits"/> when the idle phase rejects a command in the block ahead
    /// of its first phase-clearing command (it stays queued and visible), an untriggered WAIT is still counting down, or the
    /// block waits for its departure's release. Consecutive applies deliberately do NOT wait for the previous block's
    /// tracked commands to complete — completion tracking does not run while a phase is active, so gating on it would
    /// re-strand pre-arm chains like <c>PUSH; CM 5000; TAXI ...</c> whose altitude target cannot complete on the ground.
    /// </summary>
    private static IdleApply TryApplyIdleUntriggeredBlock(AircraftState aircraft, CommandBlock block, double deltaSeconds)
    {
        // An applied block may have installed a new phase (TAXI → TaxiingPhase) or cleared the
        // chain; only keep advancing while the aircraft is still idling.
        if (aircraft.Phases?.CurrentPhase is not { IsIdleAwaitingCommands: true } idlePhase)
        {
            return IdleApply.StopScan;
        }

        if ((block.ParsedCommands is not { Count: > 0 } parsed) || !IdlePhaseAcceptsBlock(idlePhase, parsed))
        {
            return IdleApply.ChainWaits;
        }

        // An untriggered WAIT holds its payload until the countdown elapses (a triggered WAIT
        // is handled by ApplyOrCountdownWait on the triggered path).
        if (block.IsWaitBlock && !CheckWaitComplete(block, aircraft, deltaSeconds))
        {
            return IdleApply.ChainWaits;
        }

        return ApplyBlock(aircraft, block) switch
        {
            BlockApplyOutcome.Applied => IdleApply.Applied,
            BlockApplyOutcome.Failed => IdleApply.StopScan,
            _ => IdleApply.ChainWaits,
        };
    }

    /// <summary>One chain's state in a queue scan.</summary>
    private enum ChainState : byte
    {
        /// <summary>Triggered blocks fire; the next untriggered block applies (idle scan) or ends the chain's scan.</summary>
        Open,

        /// <summary>Idle scan: an unmet or deferred triggered block pins the chain's order; later triggered blocks still fire.</summary>
        Broken,

        /// <summary>A triggered WAIT of the chain is counting down: later triggered blocks latch without applying.</summary>
        Holding,

        /// <summary>Nothing more of the chain is looked at in this scan.</summary>
        Blocked,
    }

    /// <summary>What a chain's frontier step leaves for the triggered-block scan.</summary>
    private enum FrontierStep
    {
        /// <summary>Nothing more of the chain this tick.</summary>
        Done,

        /// <summary>The frontier is applied and still running: the chain's following triggered blocks may fire.</summary>
        Lookahead,

        /// <summary>The frontier is a counting WAIT: the chain's following triggered blocks latch without applying.</summary>
        Latch,

        /// <summary>An apply failed and changed the queue: no more queue work this tick.</summary>
        StopTick,
    }

    /// <summary>What one block of the idle scan leaves for the rest of the scan.</summary>
    private enum IdleApply
    {
        Applied,
        ChainWaits,
        StopScan,
    }

    /// <summary>
    /// Per-chain state of one queue scan, keyed by <see cref="CommandBlock.TransmissionId"/> over caller-owned storage.
    /// It also tracks which chains the scan has met an unpassed block of, so the first one met is the chain's frontier.
    /// </summary>
    private readonly ref struct ChainScan
    {
        private const byte SeenBit = 0x80;
        private readonly Span<int> _keys;
        private readonly Span<byte> _states;

        public ChainScan(Span<int> keys, Span<byte> states, int count)
        {
            _keys = keys[..count];
            _states = states[..count];
            _states.Clear();
        }

        public int Count => _keys.Length;

        public int KeyAt(int index) => _keys[index];

        /// <summary>The chain's state; a chain the scan does not track (queued mid-scan) reads as blocked.</summary>
        public ChainState Get(int key)
        {
            int index = _keys.IndexOf(key);
            return index < 0 ? ChainState.Blocked : (ChainState)(_states[index] & ~SeenBit);
        }

        public void Set(int key, ChainState state)
        {
            int index = _keys.IndexOf(key);
            if (index >= 0)
            {
                _states[index] = (byte)((_states[index] & SeenBit) | (byte)state);
            }
        }

        /// <summary>Pins an open chain's order; a holding or blocked chain keeps its state.</summary>
        public void Break(int key)
        {
            if (Get(key) == ChainState.Open)
            {
                Set(key, ChainState.Broken);
            }
        }

        /// <summary>
        /// Whether the scan looks at <paramref name="block"/>: not passed, not applied, of a tracked chain that is not
        /// blocked, and, with <paramref name="skipFrontier"/>, not its chain's frontier.
        /// </summary>
        public bool Visits(CommandBlock block, bool skipFrontier)
        {
            int index = block.IsPassed ? -1 : _keys.IndexOf(block.TransmissionId);
            if (index < 0)
            {
                return false;
            }

            bool frontier = (_states[index] & SeenBit) == 0;
            _states[index] |= SeenBit;
            return !block.IsApplied && !(frontier && skipFrontier) && (Get(block.TransmissionId) != ChainState.Blocked);
        }
    }

    /// <summary>
    /// Acceptance pre-check of an idle block against the idle phase. It judges exactly what the dispatcher's phase gate
    /// judges — it skips every command <see cref="CommandDispatcher.ReachesPhaseGate"/> says never reaches the gate (the
    /// phase-transparent squawk/say/strip family, the report/advisory/NODEL family, the sim-control bypass and
    /// unsupported verbs),
    /// because a direct dispatch applies or refuses those without consulting the phase. A WAIT is queue mechanics, not
    /// a phase-interactive instruction — no phase accepts CanonicalCommandType.Wait. The check stops at the first
    /// command that clears the idle phase: the commands after it are judged at apply time by the phase it installs
    /// (BuildApplyAction re-reads the current phase per command), so <c>TAXI ..., HS B</c> fires while holding after
    /// pushback, the <c>HS</c> then arming on the route the TAXI built.
    /// </summary>
    private static bool IdlePhaseAcceptsBlock(Phase idlePhase, IReadOnlyList<ParsedCommand> parsed)
    {
        foreach (ParsedCommand cmd in parsed)
        {
            if ((cmd is WaitCommand) || !CommandDispatcher.ReachesPhaseGate(cmd))
            {
                continue;
            }

            CanonicalCommandType canonical = CommandDispatcher.PhaseGateType(CommandDescriber.ToCanonicalType(cmd));
            CommandAcceptance acceptance = idlePhase.CanAcceptCommand(canonical);
            if (acceptance.IsRejected)
            {
                return false;
            }

            if (acceptance.ClearsThePhase)
            {
                return true;
            }
        }

        return true;
    }

    /// <summary>
    /// Per-tick idle timer for ground aircraft. Accumulates the time an aircraft has been
    /// stopped (so a held aircraft can tell how long its yield target has been stationary)
    /// and resets the moment it moves or goes airborne.
    /// </summary>
    internal static void UpdateGroundStationaryTimer(AircraftState aircraft, double deltaSeconds)
    {
        if (aircraft.IsOnGround && aircraft.GroundSpeed <= GiveWayConstants.StationarySpeedThresholdKts)
        {
            aircraft.Ground.StationarySeconds += deltaSeconds;
        }
        else
        {
            aircraft.Ground.StationarySeconds = 0;
        }
    }

    /// <summary>
    /// Releases a direct GIVEWAY hold once the target is no longer in the way. The release is decided by where the two taxi
    /// routes meet (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState)"/>, over the whole of
    /// both routes): at a node where they meet across each other, or, for a target running head-on along ours, decided at the
    /// from-node of the edge we are on when the traffic comes down it toward us, else at the first node of ours its route shares
    /// (see <see cref="GroundConflictDetector.GiveWayRouteVerdictOf"/>), the hold lasts until the target's tail has cleared it
    /// (<see cref="UpdateSharedNodeGiveWay"/>).
    /// When either drives no route nothing shows the target has passed, and the hold lasts until it is gone or airborne or the
    /// controller releases it. When both routes exist but neither cross nor run head-on, the release is the bearing/heading
    /// geometry in <see cref="IsGiveWayMet"/>, with its safety nets (<see cref="JudgeGiveWay"/>). The traffic's speed never
    /// releases it.
    /// </summary>
    internal static void UpdateGiveWayResume(AircraftState aircraft, Func<string, AircraftState?>? aircraftLookup, double deltaSeconds)
    {
        if ((aircraft.Ground.Hold is not { Kind: HoldKind.GiveWay, YieldTarget: { } yieldTarget }) || !aircraft.IsOnGround)
        {
            aircraft.Ground.HoldElapsedSeconds = 0;
            return;
        }

        // Still on the landing runway: the give-way is judged (and ages) only once the aircraft taxis.
        if (aircraft.HasGiveWayPendingOnLandingRunway)
        {
            return;
        }

        aircraft.Ground.HoldElapsedSeconds += deltaSeconds;

        if (aircraftLookup is null)
        {
            return;
        }

        AircraftState? target = aircraftLookup(yieldTarget);
        if ((target is null) || !target.IsOnGround)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("GIVEWAY released for {Callsign}: {Target} is gone or airborne", aircraft.Callsign, yieldTarget);
            }
            ClearGiveWayHold(aircraft);
            return;
        }

        JudgeGiveWay(aircraft, yieldTarget, target, aircraftLookup);
    }

    /// <summary>
    /// The judgement of <paramref name="aircraft"/>'s GIVEWAY to <paramref name="target"/>, both on the ground. Routes that meet
    /// across each other at a node the target has still to clear, or whose target runs head-on along ours (decided at the
    /// from-node of the edge we are on when the traffic comes down it toward us, else at the first node of ours its route shares
    /// (see <see cref="GroundConflictDetector.GiveWayRouteVerdictOf"/>)), are decided there
    /// (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState)"/>, <see cref="UpdateSharedNodeGiveWay"/>),
    /// and nothing else releases the hold before it. With a route missing on either side, the hold is kept
    /// (<see cref="KeepGiveWayForRoutelessTraffic"/>). Otherwise, the routes not meeting, in order
    /// (<see cref="JudgeGiveWayWhereRoutesDoNotMeet"/>): a hold past its safety timeout (<see cref="UpdateGiveWaySafetyTimeout"/>);
    /// the pass geometry of <see cref="IsGiveWayMet"/>, kept while head-on routes still share an upcoming node; and the stalemate
    /// bypass of a stationary target (<see cref="UpdateStationaryTargetBypass"/>).
    /// The safety timeout and the bypass are for direct holds only: a deferred GIVEWAY
    /// and a queued GiveWay block (<see cref="IsQueuedGiveWayMet"/>) take the same shared-node judgement, wait while the target runs
    /// head-on along the route, and otherwise keep the pure geometry.
    /// </summary>
    private static void JudgeGiveWay(AircraftState aircraft, string yieldTarget, AircraftState target, Func<string, AircraftState?> aircraftLookup)
    {
        if (GroundConflictDetector.GiveWayRouteVerdictOf(aircraft, target) is { } verdict)
        {
            UpdateSharedNodeGiveWay(aircraft, target, verdict.Junction, verdict.Clear);
            return;
        }

        if (!HasGiveWayRoutes(aircraft, target))
        {
            KeepGiveWayForRoutelessTraffic(aircraft, yieldTarget, target);
            return;
        }

        JudgeGiveWayWhereRoutesDoNotMeet(aircraft, yieldTarget, target, aircraftLookup);
    }

    /// <summary>
    /// Whether <paramref name="aircraft"/> drives a route and <paramref name="target"/> one with a segment
    /// (<see cref="Phases.Ground.FollowingPhase.DrivenRouteOf"/>), the routes
    /// <see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState)"/> judges.
    /// With both, a null verdict means the routes do not meet; without them it means nothing.
    /// </summary>
    internal static bool HasGiveWayRoutes(AircraftState aircraft, AircraftState target) =>
        (Phases.Ground.FollowingPhase.DrivenRouteOf(aircraft) is not null) && DrivesGiveWayTrafficRoute(target);

    /// <summary>
    /// Whether <paramref name="traffic"/> drives a route with a segment (<see cref="Phases.Ground.FollowingPhase.DrivenRouteOf"/>),
    /// the traffic's half of what <see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState, TaxiRoute)"/>
    /// judges. Without one nothing can show the traffic has passed.
    /// </summary>
    internal static bool DrivesGiveWayTrafficRoute(AircraftState traffic) =>
        Phases.Ground.FollowingPhase.DrivenRouteOf(traffic) is { Segments.Count: > 0 };

    /// <summary>
    /// The GIVEWAY of <paramref name="aircraft"/> to <paramref name="target"/> when one of them drives no route: nothing can show the
    /// target has passed, so neither the pass geometry of <see cref="IsGiveWayMet"/>, the safety timeout nor the stationary bypass
    /// releases it, whatever the target's heading, speed or stopped time. It lasts until the target is gone or airborne, the
    /// controller releases it, or both routes exist and decide it. A mutual give-way still breaks its stalemate by the bypass's
    /// lower-callsign tie-break (<see cref="UpdateStationaryTargetBypass"/>).
    /// </summary>
    private static void KeepGiveWayForRoutelessTraffic(AircraftState aircraft, string yieldTarget, AircraftState target)
    {
        if (IsMutualGiveWay(aircraft, target))
        {
            UpdateStationaryTargetBypass(aircraft, yieldTarget, target);
            return;
        }

        if (LatchGiveWayKept(aircraft, KeptNoRoute, nodeId: null) && Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(KeptNoRoute, aircraft.Callsign, yieldTarget);
        }
    }

    /// <summary>
    /// Whether <paramref name="aircraft"/>'s GIVEWAY to <paramref name="target"/> is held for traffic that has stood still for at
    /// least <see cref="GiveWayConstants.TargetStationaryThresholdSeconds"/>, a hold only the traffic moving on, leaving, or the
    /// controller will end: their routes meet at a node the traffic has still to clear, or one of them drives no route (not the
    /// lower callsign of a mutual give-way with room to pass, which the bypass releases). Where both routes exist and do not meet,
    /// the stationary bypass and the safety timeout decide instead, so it is false.
    /// </summary>
    internal static bool IsHeldForStoppedTraffic(AircraftState aircraft, AircraftState target)
    {
        if (!HasWatchedTrafficStandStill(aircraft, target))
        {
            return false;
        }

        if (GroundConflictDetector.GiveWayRouteVerdictOf(aircraft, target) is { } verdict)
        {
            return !verdict.Clear && !IsMutualSharedNodeRelease(aircraft, target);
        }

        if (HasGiveWayRoutes(aircraft, target))
        {
            return false;
        }

        return !IsMutualLowerWithRoomToPass(aircraft, target);
    }

    /// <summary>
    /// Whether <paramref name="aircraft"/>, itself stopped (<see cref="GiveWayConstants.StationarySpeedThresholdKts"/>), has watched
    /// <paramref name="target"/> on the ground stand still for <see cref="GiveWayConstants.TargetStationaryThresholdSeconds"/>: the
    /// shorter of the traffic's own stopped time and the age of the hold, so traffic parked long before the GIVEWAY counts only
    /// from the hold's start.
    /// </summary>
    private static bool HasWatchedTrafficStandStill(AircraftState aircraft, AircraftState target) =>
        target.IsOnGround
        && (aircraft.GroundSpeed <= GiveWayConstants.StationarySpeedThresholdKts)
        && (Math.Min(target.Ground.StationarySeconds, aircraft.Ground.HoldElapsedSeconds) >= GiveWayConstants.TargetStationaryThresholdSeconds);

    /// <summary>
    /// Whether <paramref name="aircraft"/> is the lower callsign of a mutual give-way with <paramref name="target"/>, the one the
    /// tie-breaks let go first.
    /// </summary>
    private static bool IsLowerCallsignOfMutualGiveWay(AircraftState aircraft, AircraftState target) =>
        IsMutualGiveWay(aircraft, target) && (string.CompareOrdinal(aircraft.Callsign, target.Callsign) < 0);

    /// <summary>
    /// The mutual release of <see cref="UpdateSharedNodeGiveWay"/>: <paramref name="aircraft"/> is the lower callsign and
    /// <paramref name="target"/>'s own routes still hold it for this one.
    /// </summary>
    private static bool IsMutualSharedNodeRelease(AircraftState aircraft, AircraftState target) =>
        IsLowerCallsignOfMutualGiveWay(aircraft, target) && (GroundConflictDetector.GiveWayRouteVerdictOf(target, aircraft) is { Clear: false });

    /// <summary>
    /// The mutual release of <see cref="UpdateStationaryTargetBypass"/>: <paramref name="aircraft"/> is the lower callsign and has
    /// lateral room to pass <paramref name="target"/>.
    /// </summary>
    private static bool IsMutualLowerWithRoomToPass(AircraftState aircraft, AircraftState target) =>
        IsLowerCallsignOfMutualGiveWay(aircraft, target) && GroundConflictDetector.HasWingspanLateralClearance(aircraft, target);

    /// <summary>
    /// The judgement of a GIVEWAY whose two routes both exist and neither cross nor run head-on: the safety timeout
    /// (<see cref="UpdateGiveWaySafetyTimeout"/>), then the pass geometry of <see cref="IsGiveWayMet"/>, kept while head-on routes
    /// still share an upcoming node, then the stalemate bypass of a stationary target (<see cref="UpdateStationaryTargetBypass"/>).
    /// </summary>
    private static void JudgeGiveWayWhereRoutesDoNotMeet(
        AircraftState aircraft,
        string yieldTarget,
        AircraftState target,
        Func<string, AircraftState?> aircraftLookup
    )
    {
        if (aircraft.Ground.HoldElapsedSeconds >= GiveWayConstants.SafetyTimeoutSeconds)
        {
            UpdateGiveWaySafetyTimeout(aircraft, yieldTarget, target);
            return;
        }

        var trigger = new BlockTrigger { Type = BlockTriggerType.GiveWay, TargetCallsign = yieldTarget };
        if (IsGiveWayMet(aircraft, trigger, aircraftLookup))
        {
            // Geometry says the target is past, but head-on traffic whose route still meets ours at an upcoming node is still in
            // our way at that intersection — keep holding.
            if (GroundConflictDetector.ShareUpcomingNode(aircraft, target))
            {
                if (LatchGiveWayKept(aircraft, KeptPastButRoutesMeetAhead, nodeId: null))
                {
                    if (Log.IsEnabled(LogLevel.Debug))
                    {
                        Log.LogDebug(KeptPastButRoutesMeetAhead, aircraft.Callsign, yieldTarget);
                    }
                }

                return;
            }

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("GIVEWAY released for {Callsign}: no shared node with {Target}, and it is past", aircraft.Callsign, yieldTarget);
            }
            ClearGiveWayHold(aircraft);
            return;
        }

        UpdateStationaryTargetBypass(aircraft, yieldTarget, target);
    }

    /// <summary>
    /// A hold past <see cref="GiveWayConstants.SafetyTimeoutSeconds"/> that no shared node decides (e.g. a typo'd-but-real
    /// distant target that will never satisfy the geometry) auto-releases — but only when releasing won't drive straight into
    /// the target. A target still close and dead ahead keeps the hold (the conflict detector continues to manage proximity); a
    /// distant or laterally-clear target releases as intended.
    /// </summary>
    private static void UpdateGiveWaySafetyTimeout(AircraftState aircraft, string yieldTarget, AircraftState target)
    {
        bool clearToProceed =
            GroundConflictDetector.HasWingspanLateralClearance(aircraft, target)
            || (GeoMath.DistanceNm(aircraft.Position, target.Position) > GiveWayConstants.SafetyTimeoutClearDistanceNm);
        if (clearToProceed)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "GIVEWAY safety timeout fired for {Callsign} after {Seconds:F0}s waiting on {Target}",
                    aircraft.Callsign,
                    aircraft.Ground.HoldElapsedSeconds,
                    yieldTarget
                );
            }
            ClearGiveWayHold(aircraft);
            return;
        }

        if (LatchGiveWayKept(aircraft, KeptPastSafetyTimeout, nodeId: null))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(KeptPastSafetyTimeout, aircraft.Callsign, yieldTarget);
            }
        }
    }

    /// <summary>
    /// Geometry says the target is still in the way. Break a stalemate: when the target has been stationary long enough and
    /// there is lateral room to bypass it, proceed. In a mutual yield (target is giving way to us) a deterministic callsign
    /// tie-break ensures only the lower-callsign aircraft releases first, so both never proceed on the same tick.
    /// </summary>
    private static void UpdateStationaryTargetBypass(AircraftState aircraft, string yieldTarget, AircraftState target)
    {
        if (target.Ground.StationarySeconds < GiveWayConstants.TargetStationaryThresholdSeconds)
        {
            if (LatchGiveWayKept(aircraft, KeptStillInTheWay, nodeId: null))
            {
                LogGiveWayKeptStillInTheWay(aircraft, yieldTarget);
            }

            return;
        }

        bool mutual = IsMutualGiveWay(aircraft, target);
        if (mutual && !IsLowerCallsignOfMutualGiveWay(aircraft, target))
        {
            if (LatchGiveWayKept(aircraft, KeptLowerCallsignFirst, nodeId: null))
            {
                LogGiveWayKeptLowerCallsignFirst(aircraft, yieldTarget);
            }

            return;
        }

        if (mutual ? IsMutualLowerWithRoomToPass(aircraft, target) : GroundConflictDetector.HasWingspanLateralClearance(aircraft, target))
        {
            LogStationaryBypassFired(aircraft, yieldTarget, target);
            ClearGiveWayHold(aircraft);
            return;
        }

        if (LatchGiveWayKept(aircraft, KeptNoRoomToPass, nodeId: null))
        {
            LogGiveWayKeptNoRoomToPass(aircraft, yieldTarget);
        }
    }

    /// <summary>
    /// The GIVEWAY of <paramref name="aircraft"/> to <paramref name="target"/> while their routes meet across each other, or head-on,
    /// at <paramref name="junction"/>'s node (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState)"/>):
    /// it is met once the target's tail has cleared the node (7110.65 3-7-2.a). A merge, where both routes leave the node the same
    /// way, is no exception: the in-trail spacing of the shared taxiway takes over only once the tail has cleared it. Before that
    /// only a mutual give-way releases the hold, which the callsign sorting first ordinally leaves first while the other's own
    /// routes still hold it for this one (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState)"/>
    /// from its side says not clear, across or head-on), so the pair never deadlocks. Once the other is in the junction, its
    /// routes no longer holding it, it goes first and this one keeps holding.
    /// </summary>
    private static void UpdateSharedNodeGiveWay(
        AircraftState aircraft,
        AircraftState target,
        GroundConflictDetector.GiveWayJunction junction,
        bool clear
    )
    {
        if (clear)
        {
            LogSharedNodeReleased(aircraft, target, junction);
            ClearGiveWayHold(aircraft);
            return;
        }

        if (IsMutualSharedNodeRelease(aircraft, target))
        {
            LogMutualGiveWayReleased(aircraft, target, junction);
            ClearGiveWayHold(aircraft);
            return;
        }

        if (LatchGiveWayKept(aircraft, KeptShortOfSharedNode, junction.NodeId))
        {
            LogKeptShortOfSharedNode(aircraft, target, junction);
        }
    }

    private static void LogGiveWayKeptStillInTheWay(AircraftState aircraft, string yieldTarget)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(KeptStillInTheWay, aircraft.Callsign, yieldTarget);
        }
    }

    private static void LogGiveWayKeptLowerCallsignFirst(AircraftState aircraft, string yieldTarget)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(KeptLowerCallsignFirst, aircraft.Callsign, yieldTarget);
        }
    }

    private static void LogGiveWayKeptNoRoomToPass(AircraftState aircraft, string yieldTarget)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(KeptNoRoomToPass, aircraft.Callsign, yieldTarget);
        }
    }

    private static void LogStationaryBypassFired(AircraftState aircraft, string yieldTarget, AircraftState target)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "GIVEWAY target-stationary fallback fired for {Callsign} bypassing {Target} (stationary {Seconds:F0}s)",
                aircraft.Callsign,
                yieldTarget,
                target.Ground.StationarySeconds
            );
        }
    }

    private static void LogSharedNodeReleased(AircraftState aircraft, AircraftState target, GroundConflictDetector.GiveWayJunction junction)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "GIVEWAY released for {Callsign}: {Target}'s tail is {TailPast:F0} ft past shared node {Node} (needs {Required:F0} ft)",
                aircraft.Callsign,
                target.Callsign,
                junction.TailPastFt,
                junction.NodeId,
                junction.RequiredPastFt
            );
        }
    }

    private static void LogMutualGiveWayReleased(AircraftState aircraft, AircraftState target, GroundConflictDetector.GiveWayJunction junction)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "GIVEWAY released for {Callsign}: {Target} gives way to it too at shared node {Node}, and the lower callsign goes first",
                aircraft.Callsign,
                target.Callsign,
                junction.NodeId
            );
        }
    }

    private static void LogKeptShortOfSharedNode(AircraftState aircraft, AircraftState target, GroundConflictDetector.GiveWayJunction junction)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "GIVEWAY kept for {Callsign}: {Target}'s tail is {TailPast:F0} ft past shared node {Node}, short of the {Required:F0} ft it needs",
                aircraft.Callsign,
                target.Callsign,
                junction.TailPastFt,
                junction.NodeId,
                junction.RequiredPastFt
            );
        }
    }

    private const string KeptPastButRoutesMeetAhead = "GIVEWAY kept for {Callsign}: {Target} is past, but their routes still meet ahead";

    private const string KeptPastSafetyTimeout = "GIVEWAY kept for {Callsign} past its safety timeout: {Target} is close and dead ahead";

    private const string KeptStillInTheWay = "GIVEWAY kept for {Callsign}: no shared node with {Target}, and it is still in the way";

    private const string KeptNoRoute = "GIVEWAY kept for {Callsign}: a route is missing, so nothing shows {Target} has passed";

    private const string KeptLowerCallsignFirst = "GIVEWAY kept for {Callsign}: {Target} gives way to it too, and the lower callsign goes first";

    private const string KeptNoRoomToPass = "GIVEWAY kept for {Callsign}: {Target} is stationary, but there is no room to pass it";

    private const string KeptShortOfSharedNode =
        "GIVEWAY kept for {Callsign}: {Target}'s tail is {TailPast:F0} ft past shared node {Node}, short of the {Required:F0} ft it needs";

    /// <summary>
    /// The "kept" line last logged for each GIVEWAY hold: its message and the shared node it named. The judgement runs every
    /// tick, so a kept line is logged only when its reason changes (<see cref="LatchGiveWayKept"/>); keyed by the hold itself,
    /// so a new GIVEWAY starts unlatched.
    /// </summary>
    private static readonly ConditionalWeakTable<HoldDirective, KeptGiveWayLog> LoggedGiveWayKept = [];

    /// <summary>A "kept" line logged for a GIVEWAY hold: its message template and the shared node it named, if any.</summary>
    private sealed record KeptGiveWayLog(string Message, int? NodeId);

    /// <summary>
    /// The judgement last logged for each deferred GIVEWAY or queued GiveWay trigger, keyed by that object: both are judged every
    /// tick, so a judgement is logged only when it changes (<see cref="LatchGiveWayJudgement(DeferredDispatch, bool?, int?)"/>). The
    /// latch is for the log only, never read by a judgement; a restored deferral or trigger starts unlatched.
    /// </summary>
    private static readonly ConditionalWeakTable<object, GiveWayJudgementLog> LoggedGiveWayJudgements = [];

    /// <summary>A judgement logged for a deferred GIVEWAY or a queued GiveWay trigger: its verdict and the shared node it named, if any.</summary>
    private sealed record GiveWayJudgementLog(bool? Verdict, int? NodeId);

    /// <summary>Whether this judgement of <paramref name="deferral"/> differs from the last one logged for it, latching it when it does.</summary>
    internal static bool LatchGiveWayJudgement(DeferredDispatch deferral, bool? verdict, int? nodeId) =>
        LatchGiveWayJudgementOf(deferral, verdict, nodeId);

    /// <summary>Whether this judgement of <paramref name="trigger"/> differs from the last one logged for it, latching it when it does.</summary>
    internal static bool LatchGiveWayJudgement(BlockTrigger trigger, bool? verdict, int? nodeId) => LatchGiveWayJudgementOf(trigger, verdict, nodeId);

    private static bool LatchGiveWayJudgementOf(object owner, bool? verdict, int? nodeId)
    {
        var judgement = new GiveWayJudgementLog(verdict, nodeId);
        if (LoggedGiveWayJudgements.TryGetValue(owner, out GiveWayJudgementLog? last) && (last == judgement))
        {
            return false;
        }

        LoggedGiveWayJudgements.AddOrUpdate(owner, judgement);
        return true;
    }

    /// <summary>
    /// Whether the "kept" line <paramref name="message"/> at <paramref name="nodeId"/> differs from the last one logged for
    /// <paramref name="aircraft"/>'s hold, latching it when it does.
    /// </summary>
    private static bool LatchGiveWayKept(AircraftState aircraft, string message, int? nodeId)
    {
        if (aircraft.Ground.Hold is not { } hold)
        {
            return false;
        }

        if (LoggedGiveWayKept.TryGetValue(hold, out KeptGiveWayLog? last) && (last.Message == message) && (last.NodeId == nodeId))
        {
            return false;
        }

        LoggedGiveWayKept.AddOrUpdate(hold, new KeptGiveWayLog(message, nodeId));
        return true;
    }

    /// <summary>Whether <paramref name="target"/> is itself giving way to <paramref name="aircraft"/>.</summary>
    private static bool IsMutualGiveWay(AircraftState aircraft, AircraftState target) =>
        (target.Ground.Hold is { Kind: HoldKind.GiveWay, YieldTarget: { } targetYield })
        && string.Equals(targetYield, aircraft.Callsign, StringComparison.OrdinalIgnoreCase);

    private static void ClearGiveWayHold(AircraftState aircraft)
    {
        aircraft.Ground.Hold = null;
        aircraft.Ground.HoldElapsedSeconds = 0;
    }

    /// <summary>
    /// While a phase owns a grounded aircraft (lined up, taking off, taxiing), completion tracking does not run, so
    /// the on-ground Altitude escape in <see cref="UpdateBlockCompletion"/> never reaches a climb issued there.
    /// Marks every applied block's pending Altitude command complete on the ground, giving the same answer that
    /// escape gives, so the chain's frontier passes the climb once the phases end. The altitude target stays armed for
    /// departure, and no other command type is touched: the phase owns heading and navigation, and a WAIT
    /// countdown runs elsewhere.
    /// </summary>
    private static void CompleteGroundedAltitudeCommands(AircraftState aircraft)
    {
        if (!aircraft.IsOnGround)
        {
            return;
        }

        foreach (CommandBlock block in aircraft.Queue.Blocks)
        {
            if (!block.IsApplied)
            {
                continue;
            }

            foreach (TrackedCommand cmd in block.Commands)
            {
                if (cmd.Type == TrackedCommandType.Altitude)
                {
                    cmd.IsComplete = true;
                }
            }
        }
    }

    private static void UpdateBlockCompletion(AircraftState aircraft, CommandBlock block, double deltaSeconds, TerminalSpeedCylinders cylinders)
    {
        foreach (TrackedCommand cmd in block.Commands)
        {
            if (cmd.IsComplete)
            {
                continue;
            }

            cmd.IsComplete = cmd.Type switch
            {
                TrackedCommandType.Heading => IsHeadingReached(aircraft),
                // On the ground the altitude loop never runs (UpdateAltitude early-returns), so the
                // target can't be reached and nulled; treat a grounded altitude assignment as
                // accepted-and-pending — the chain advances while TargetAltitude stays armed for departure.
                TrackedCommandType.Altitude => (aircraft.Targets.TargetAltitude is null) || aircraft.IsOnGround,
                // A speed the 91.117 clamp holds the aircraft short of keeps its target standing (ArriveAtGoal), so the
                // assignment being flown out no longer shows as a null target; the aircraft is at the fastest speed it
                // may fly here and the instruction is as done as it can be, which is what the chain advances on.
                TrackedCommandType.Speed => (aircraft.Targets.TargetSpeed is null) || IsSpeedAssignmentHeldAtSpeedLimit(aircraft, cylinders),
                TrackedCommandType.Navigation => !aircraft.Targets.HasRouteToFly,
                TrackedCommandType.Established => IsEstablishedOnRoute(aircraft),
                TrackedCommandType.Immediate => true,
                TrackedCommandType.Wait => CheckWaitComplete(block, aircraft, deltaSeconds),
                _ => true,
            };
        }
    }

    private static bool IsHeadingReached(AircraftState aircraft)
    {
        if (aircraft.Targets.HasRouteToFly)
        {
            return false;
        }

        if (aircraft.Targets.TargetTrueHeading is not { } target)
        {
            return true;
        }

        double diff = NormalizeAngle(aircraft.TrueHeading.Degrees - target.Degrees);
        return Math.Abs(diff) < HeadingSnapDeg;
    }

    /// <summary>
    /// Whether a JRADI or JAWY follow-on is established: its intercept has applied (the block is only checked once applied)
    /// and the ground track is within the radial-intercept tolerance of the course to the active fix, the inbound course or the
    /// airway leg. Track, not heading: in a crosswind the aircraft holds a wind-corrected heading off the course it flies. A
    /// route already flown out counts as established, so the chain never waits past the fix.
    /// </summary>
    private static bool IsEstablishedOnRoute(AircraftState aircraft)
    {
        NavigationTarget? active = aircraft.Targets.NavigationRoute.Find(t => !t.IsClearanceLimitDirect);
        if (active is null)
        {
            return true;
        }

        double course = GeoMath.BearingTo(aircraft.Position, active.Position);
        return Math.Abs(NormalizeAngle(aircraft.TrueTrack.Degrees - course)) < RadialInterceptDeg;
    }

    private static bool CheckWaitComplete(CommandBlock block, AircraftState aircraft, double deltaSeconds)
    {
        if (block.WaitRemainingSeconds > 0)
        {
            block.WaitRemainingSeconds -= deltaSeconds;
            return block.WaitRemainingSeconds <= 0;
        }

        if (block.WaitRemainingDistanceNm > 0)
        {
            double distanceTraveled = (aircraft.GroundSpeed / 3600.0) * deltaSeconds;
            block.WaitRemainingDistanceNm -= distanceTraveled;
            return block.WaitRemainingDistanceNm <= 0;
        }

        return true;
    }

    private static bool IsTriggerMet(AircraftState aircraft, CommandBlock block, double deltaSeconds, Func<string, AircraftState?>? aircraftLookup)
    {
        BlockTrigger trigger = block.Trigger!;
        return trigger.Type switch
        {
            BlockTriggerType.ReachAltitude => trigger.Altitude.HasValue
                && Math.Abs(aircraft.Altitude - trigger.Altitude.Value) < ReachAltitudeToleranceFt(aircraft, deltaSeconds),
            BlockTriggerType.ReachFix => trigger.FixLat.HasValue
                && trigger.FixLon.HasValue
                && GeoMath.DistanceNm(aircraft.Position, new LatLon(trigger.FixLat.Value, trigger.FixLon.Value)) < NavArrivalNm,
            BlockTriggerType.InterceptRadial => trigger.FixLat.HasValue
                && trigger.FixLon.HasValue
                && trigger.TrueRadial.HasValue
                && IsRadialIntercepted(aircraft, trigger),
            BlockTriggerType.ReachFrdPoint => trigger.TargetLat.HasValue
                && trigger.TargetLon.HasValue
                && GeoMath.DistanceNm(aircraft.Position, new LatLon(trigger.TargetLat.Value, trigger.TargetLon.Value)) < FrdArrivalNm,
            BlockTriggerType.GiveWay => IsQueuedGiveWayMet(aircraft, trigger, aircraftLookup),
            BlockTriggerType.DistanceFinal => IsDistanceFinalMet(aircraft, trigger),
            BlockTriggerType.OnHandoff => aircraft.Track.HandoffAccepted,
            BlockTriggerType.AtGroundEntity => IsGroundEntityReached(aircraft, trigger),
            BlockTriggerType.EnteringHoldingAfterExit => aircraft.Phases?.CurrentPhase is Yaat.Sim.Phases.Ground.HoldingAfterExitPhase,
            BlockTriggerType.AfterRunwayCrossing => IsAfterRunwayCrossingMet(aircraft, block),
            BlockTriggerType.AfterCycleTerminator => IsAfterCycleTerminatorMet(aircraft, block),
            BlockTriggerType.AfterDepartureTurnGate => IsAfterDepartureTurnGateMet(aircraft, block),
            _ => true,
        };
    }

    /// <summary>
    /// Capture band for a <see cref="BlockTriggerType.ReachAltitude"/> trigger. The altitude is
    /// only sampled once per tick, so a fixed band narrower than one tick of travel can be
    /// stepped clean over — an expedited dive covers well over 20 ft per sub-tick, and the
    /// trigger would then never fire. Widening the band to one tick of travel guarantees at
    /// least one sample lands inside it.
    /// </summary>
    private static double ReachAltitudeToleranceFt(AircraftState aircraft, double deltaSeconds) =>
        Math.Max(AltitudeSnapFt, Math.Abs(aircraft.VerticalSpeed) / 60.0 * deltaSeconds);

    /// <summary>
    /// Whether <paramref name="follow"/> is done crossing <paramref name="runway"/>: its crossing clearance spent (off the pavement)
    /// and the follower's tail and wingtips past its bars (no longer among <see cref="Yaat.Sim.Phases.Ground.FollowingPhase.ExitingRunways"/>).
    /// </summary>
    private static bool IsDoneCrossing(Yaat.Sim.Phases.Ground.FollowingPhase follow, RunwayIdentifier runway) =>
        !follow.CrossingClearedRunways.Any(r => r.Overlaps(runway)) && !follow.ExitingRunways.Any(r => r.Overlaps(runway));

    /// <summary>
    /// Latches <see cref="CommandBlock.TriggerMet"/> on every other unapplied block of <paramref name="aircraft"/>'s queue waiting on
    /// the same follow crossing as <paramref name="met"/>, so the blocks chained behind it are not stranded once it changes the phase.
    /// </summary>
    private static void LatchSiblingFollowCrossingTriggers(AircraftState aircraft, CommandBlock met, IReadOnlyList<RunwayIdentifier> runways)
    {
        foreach (CommandBlock block in aircraft.Queue.Blocks)
        {
            if (
                !ReferenceEquals(block, met)
                && !block.IsApplied
                && (block.Trigger is { Type: BlockTriggerType.AfterRunwayCrossing, FollowCrossingRunways: { } other })
                && other.SequenceEqual(runways)
            )
            {
                block.TriggerMet = true;
            }
        }
    }

    /// <summary>
    /// Latches when the aircraft enters <see cref="Yaat.Sim.Phases.Ground.CrossingRunwayPhase"/>,
    /// fires once it has exited that phase — regardless of what phase comes
    /// next. The latch is the load-bearing piece: it distinguishes the
    /// pre-crossing armed state (where the aircraft is still in
    /// <see cref="Yaat.Sim.Phases.Ground.HoldingShortPhase"/> or
    /// <see cref="Yaat.Sim.Phases.Ground.TaxiingPhase"/> heading toward the
    /// crossing) from the post-crossing fired state (where the aircraft may
    /// land directly in HoldingShortPhase of the next parallel runway with no
    /// taxiing gap, as at OAK 28R→28L on taxiway B).
    /// </summary>
    private static bool IsAfterRunwayCrossingMet(AircraftState aircraft, CommandBlock block)
    {
        Phase? phase = aircraft.Phases?.CurrentPhase;

        // A FOLLOWG follower crosses inside its follow, never in a CrossingRunwayPhase: the trigger fires once the follow is done with
        // every runway the CROSS named. The blocks chained with this one share its trigger and fire behind it by the `;` rules, even
        // once the block that fired has changed the phase.
        if (block.Trigger!.FollowCrossingRunways is { } followRunways)
        {
            if ((phase is not Yaat.Sim.Phases.Ground.FollowingPhase follow) || !followRunways.All(r => IsDoneCrossing(follow, r)))
            {
                return false;
            }

            LatchSiblingFollowCrossingTriggers(aircraft, block, followRunways);
            return true;
        }

        if (phase is Yaat.Sim.Phases.Ground.CrossingRunwayPhase)
        {
            block.TriggerCrossingObserved = true;
            return false;
        }

        return block.TriggerCrossingObserved;
    }

    /// <summary>
    /// Latches when the aircraft enters a cycle-terminator phase — touch-and-go, stop-and-go,
    /// low approach or go-around — and fires once it has left that phase and is airborne again.
    /// The latch is what makes the trigger mean "after the next one": an aircraft issued
    /// <c>OTG</c> while already climbing out has no terminator behind it, so the block simply
    /// waits for the next circuit rather than firing immediately. The airborne check keeps a
    /// stop-and-go from firing during its stop on the runway, where the phase has ended for the
    /// roll but the aircraft has not gone anywhere yet.
    /// </summary>
    internal static bool IsAfterCycleTerminatorMet(AircraftState aircraft, CommandBlock block)
    {
        // A terminator held behind a boundary hold is still the terminator: the climb-out after it has not begun.
        Phase? phase = aircraft.Phases?.EffectivePhase;
        if (
            phase
            is Yaat.Sim.Phases.Tower.TouchAndGoPhase
                or Yaat.Sim.Phases.Tower.StopAndGoPhase
                or Yaat.Sim.Phases.Tower.LowApproachPhase
                or Yaat.Sim.Phases.Tower.GoAroundPhase
        )
        {
            block.TriggerTerminatorObserved = true;
            return false;
        }

        if (HasLandedFullStop(aircraft, phase))
        {
            MarkTriggerMissed(block);
            return false;
        }

        return block.TriggerTerminatorObserved && !aircraft.IsOnGround;
    }

    /// <summary>
    /// <see cref="BlockTriggerType.AfterDepartureTurnGate"/>: the direct queued beside a takeoff clearance fires once the
    /// initial climb's turn gate passes (<see cref="Yaat.Sim.Phases.Tower.InitialClimbPhase.TurnGateReached"/>), or, behind a
    /// pattern-exit departure, which flies no initial climb, once its <see cref="Yaat.Sim.Phases.Pattern.PatternExitPhase"/>
    /// completed (<see cref="PatternExitVerdict"/>). While the initial climb runs the block latches that it was seen
    /// (<see cref="CommandBlock.TriggerClimbObserved"/>) and, VFR, the runway's departure end; while the aircraft is airborne
    /// ahead of a pattern exit it latches that (<see cref="CommandBlock.TriggerPatternExitObserved"/>). Once the initial climb
    /// is over (a climb that ended under the gate, a SID handed off to its coded legs) the airborne aircraft flies it at once,
    /// VFR only past the departure end (AIM 4-3-3, FIG 4-3-2 Key). It waits while a takeoff or the initial climb is still ahead
    /// under a standing clearance. Otherwise (CTOC on the runway, a rejected takeoff, a helicopter cancelled into a hover, a
    /// pattern exit replaced before it completed) there is no departure to fly it on: the block is marked missed and
    /// <see cref="DiscardMissedTriggerBlocks"/> drops it with the rest of its transmission (P/CG UNABLE).
    /// </summary>
    internal static bool IsAfterDepartureTurnGateMet(AircraftState aircraft, CommandBlock block)
    {
        if ((DepartureTurnGateWhileDeparting(aircraft, block) ?? PatternExitVerdict(aircraft, block)) is { } verdict)
        {
            return verdict;
        }

        if (aircraft.IsOnGround || !block.TriggerClimbObserved)
        {
            MarkTriggerMissed(block);
            return false;
        }

        return block.TriggerDepartureEnd?.IsPassedBy(aircraft.Position) ?? true;
    }

    /// <summary>
    /// The <see cref="IsAfterDepartureTurnGateMet"/> verdict while the departure is still flown: in the initial climb, its turn
    /// gate (latching the climb and, VFR, its departure end on <paramref name="block"/>); false while the aircraft holds its
    /// takeoff clearance; false while it is airborne ahead of a pattern exit that has not completed (latching that). Null once
    /// none of these holds.
    /// </summary>
    private static bool? DepartureTurnGateWhileDeparting(AircraftState aircraft, CommandBlock block)
    {
        if (aircraft.Phases?.EffectivePhase is Yaat.Sim.Phases.Tower.InitialClimbPhase climb)
        {
            block.TriggerClimbObserved = true;
            block.TriggerDepartureEnd = climb.VfrDepartureEnd;
            return climb.TurnGateReached(aircraft);
        }

        if (HoldsTakeoffClearance(aircraft.Phases))
        {
            return false;
        }

        if (aircraft.IsOnGround || (aircraft.Phases?.Phases.Exists(IsPatternExitAhead) != true))
        {
            return null;
        }

        block.TriggerPatternExitObserved = true;
        return false;
    }

    /// <summary>
    /// The <see cref="IsAfterDepartureTurnGateMet"/> verdict behind a pattern exit the block saw ahead
    /// (<see cref="CommandBlock.TriggerPatternExitObserved"/>), once that exit is no longer pending or running: true when its
    /// <see cref="Yaat.Sim.Phases.Pattern.PatternExitPhase"/> completed; otherwise closed traffic, a pattern entry or a vector
    /// took its place, and the block is marked missed. Null for a block that never saw a pattern exit.
    /// </summary>
    private static bool? PatternExitVerdict(AircraftState aircraft, CommandBlock block)
    {
        if (!block.TriggerPatternExitObserved)
        {
            return null;
        }

        if (aircraft.Phases?.Phases.Exists(IsCompletedPatternExit) == true)
        {
            return true;
        }

        MarkTriggerMissed(block);
        return false;
    }

    /// <summary>A pattern exit's terminal leg (<see cref="Yaat.Sim.Phases.Pattern.PatternExitPhase"/>) that completed on its heading.</summary>
    private static bool IsCompletedPatternExit(Phase phase) => phase is Yaat.Sim.Phases.Pattern.PatternExitPhase { Status: PhaseStatus.Completed };

    /// <summary>A pattern exit's terminal leg (<see cref="Yaat.Sim.Phases.Pattern.PatternExitPhase"/>) that is pending or running.</summary>
    private static bool IsPatternExitAhead(Phase phase) =>
        (phase is Yaat.Sim.Phases.Pattern.PatternExitPhase) && (phase.Status is PhaseStatus.Pending or PhaseStatus.Active);

    /// <summary>
    /// The aircraft still holds a takeoff clearance it has not finished flying: one stored for the taxi to the runway, or a
    /// takeoff or initial climb still ahead or running with no line-up-and-wait on the way whose clearance was cancelled.
    /// </summary>
    private static bool HoldsTakeoffClearance(PhaseList? phases)
    {
        if (phases is null)
        {
            return false;
        }

        return (phases.DepartureClearance is { Type: ClearanceType.ClearedForTakeoff })
            || (phases.Phases.Exists(IsDepartureAhead) && !phases.Phases.Exists(IsUnclearedLineUpAndWait));
    }

    /// <summary>A takeoff (fixed-wing or helicopter) or an initial climb that is pending or running.</summary>
    private static bool IsDepartureAhead(Phase phase) =>
        (phase is Yaat.Sim.Phases.Tower.TakeoffPhase or Yaat.Sim.Phases.Tower.HelicopterTakeoffPhase or Yaat.Sim.Phases.Tower.InitialClimbPhase)
        && (phase.Status is PhaseStatus.Pending or PhaseStatus.Active);

    /// <summary>A pending or running line-up-and-wait whose takeoff clearance was cancelled.</summary>
    private static bool IsUnclearedLineUpAndWait(Phase phase) =>
        (phase is Yaat.Sim.Phases.Tower.LinedUpAndWaitingPhase { HasTakeoffClearance: false })
        && (phase.Status is PhaseStatus.Pending or PhaseStatus.Active);

    /// <summary>
    /// The aircraft has ended the cycle on the runway instead of climbing out of it: rolling out from a
    /// full-stop landing, or already off the runway. Detected the same way the terminator latch is —
    /// from the phase the aircraft is in — so a block armed on the approach and a block that latched
    /// during the terminator are both caught.
    /// </summary>
    private static bool HasLandedFullStop(AircraftState aircraft, Yaat.Sim.Phases.Phase? phase) =>
        (phase is Yaat.Sim.Phases.Ground.RunwayExitPhase or Yaat.Sim.Phases.Ground.HoldingAfterExitPhase)
        || ((phase is Yaat.Sim.Phases.Tower.LandingPhase or Yaat.Sim.Phases.Tower.HelicopterLandingPhase) && aircraft.IsOnGround);

    /// <summary>
    /// A latched condition can no longer be met: for <c>OTG</c> the aircraft landed full stop, so there is no climb-out for
    /// the block to fire on; for the departure turn gate there is no departure left. Only the flag is set here; the removal and the warning belong
    /// to <see cref="DiscardMissedTriggerBlocks"/>, which runs where the block list may be
    /// mutated. An aircraft cleared for the option becomes a departure only once it touches down and
    /// continues (7110.65 §3-8-2); a full stop ends the cycle instead, and the pilot simply could not
    /// comply with the queued instruction — P/CG UNABLE.
    /// </summary>
    private static void MarkTriggerMissed(CommandBlock block) => block.TriggerMissed = true;

    /// <summary>
    /// Drops the blocks whose <see cref="BlockTriggerType.AfterCycleTerminator"/> or
    /// <see cref="BlockTriggerType.AfterDepartureTurnGate"/> condition was marked missed
    /// (<see cref="MarkTriggerMissed"/>), and tells the RPO. Done here rather than at
    /// detection time because the detection runs inside the queue scans, which must not mutate the block
    /// list under themselves; one pass at the top of the queue update owns the removal.
    ///
    /// <para>The rest of the missed block's own transmission goes with it
    /// (<see cref="CommandQueue.DiscardChainRemainder"/>, the same abort a fire-time failure runs): the
    /// follow-on instructions were premised on the one that can no longer happen. The warning quotes the
    /// source text verbatim — never through a runway de-padder, which would turn the <c>015</c> of
    /// <c>OTG MLT 28R 015</c> into a <c>15</c> that reads as a runway.</para>
    /// </summary>
    private static void DiscardMissedTriggerBlocks(AircraftState aircraft)
    {
        CommandQueue queue = aircraft.Queue;
        for (int i = queue.Blocks.Count - 1; i >= 0; i--)
        {
            CommandBlock block = queue.Blocks[i];
            if (block.IsApplied || !block.TriggerMissed || !IsDroppedWhenMissed(block.Trigger))
            {
                continue;
            }

            List<string> discarded = queue.DiscardChainRemainder(block);
            int index = queue.Blocks.IndexOf(block);
            if (index >= 0)
            {
                queue.Blocks.RemoveAt(index);
            }

            string src = !string.IsNullOrEmpty(block.SourceCommandText)
                ? block.SourceCommandText
                : (!string.IsNullOrEmpty(block.Description) ? block.Description : block.NaturalDescription);
            string warning = $"{aircraft.Callsign} {src}: unable — {MissedReason(block)}";
            if (discarded.Count > 0)
            {
                warning += $" — rest of transmission discarded: {string.Join("; ", discarded)}";
            }
            aircraft.PendingWarnings.Add(warning);
        }
    }

    /// <summary>A trigger whose missed block is dropped by <see cref="DiscardMissedTriggerBlocks"/>.</summary>
    private static bool IsDroppedWhenMissed(BlockTrigger? trigger) =>
        trigger?.Type is BlockTriggerType.AfterCycleTerminator or BlockTriggerType.AfterDepartureTurnGate;

    /// <summary>
    /// Why a missed block's condition can no longer be met, as its warning words it: behind a takeoff clearance, a pattern exit
    /// replaced before it completed or a clearance that no longer stands; for <c>OTG</c>, a full-stop landing.
    /// </summary>
    private static string MissedReason(CommandBlock block) =>
        block.Trigger?.Type is not BlockTriggerType.AfterDepartureTurnGate ? "landed full stop"
        : block.TriggerPatternExitObserved ? "the pattern exit was cancelled"
        : "no longer cleared for takeoff";

    private static bool IsGroundEntityReached(AircraftState aircraft, BlockTrigger trigger)
    {
        // Taxiway-only triggers fire from TaxiingPhase via NotifyGroundEntityReached;
        // there's no per-tick "am I on taxiway X" check here. The route cursor is the
        // source of truth and only the phase callback knows when it transitions.
        if (trigger.GroundKind == GroundEntityKind.Taxiway)
        {
            return false;
        }

        if (!trigger.FixLat.HasValue || !trigger.FixLon.HasValue)
        {
            return false;
        }

        return GeoMath.DistanceNm(aircraft.Position, new LatLon(trigger.FixLat.Value, trigger.FixLon.Value)) < GroundArrivalNm;
    }

    internal static bool IsGiveWayMet(AircraftState aircraft, BlockTrigger trigger, Func<string, AircraftState?>? aircraftLookup)
    {
        if (trigger.TargetCallsign is null || aircraftLookup is null)
        {
            return true;
        }

        AircraftState? target = aircraftLookup(trigger.TargetCallsign);
        if (target is null || !target.IsOnGround)
        {
            // Target is gone or airborne — no conflict
            return true;
        }

        // The held aircraft proceeds only when the target is no longer in the way:
        // either behind us (opposite-direction case) or ahead and moving away
        // (same-direction case). Distance alone is not a release condition — for
        // ground BEHIND, the target is virtually always >0.1 nm away when the
        // command is issued (that's the point of issuing it).
        double headingDiff = Math.Abs(aircraft.TrueHeading.Degrees - target.TrueHeading.Degrees);
        if (headingDiff > 180)
        {
            headingDiff = 360 - headingDiff;
        }

        double bearingToTarget = GeoMath.BearingTo(aircraft.Position, target.Position);
        double diffToTarget = Math.Abs(aircraft.TrueHeading.Degrees - bearingToTarget);
        if (diffToTarget > 180)
        {
            diffToTarget = 360 - diffToTarget;
        }

        // Opposite direction: conflict resolved when no longer head-on
        if (headingDiff > 120)
        {
            return diffToTarget > 90;
        }

        // Same direction: conflict resolved when target is ahead of us
        if (headingDiff < 60)
        {
            return diffToTarget < 90;
        }

        // Neither same nor opposite — no conflict
        return true;
    }

    /// <summary>
    /// The trigger of a GiveWay block queued behind other blocks. The route the aircraft is driving decides first, as in
    /// <see cref="JudgeGiveWay"/>: what the routes say is final, either way
    /// (<see cref="GroundConflictDetector.GiveWayRouteVerdictOf(AircraftState, AircraftState, TaxiRoute)"/>: a crossing, or
    /// decided at the from-node of the edge we are on when the traffic comes down it toward us, else at the first node of ours its route shares
    /// (see <see cref="GroundConflictDetector.GiveWayRouteVerdictOf"/>)). With no node to decide, the geometry of
    /// <see cref="IsGiveWayMet"/> stands when the target drives a route, and the block waits when it drives none. With no route of
    /// its own to judge, the geometry stands.
    /// </summary>
    private static bool IsQueuedGiveWayMet(AircraftState aircraft, BlockTrigger trigger, Func<string, AircraftState?>? aircraftLookup)
    {
        if (
            (trigger.TargetCallsign is not { } targetCallsign)
            || (aircraftLookup?.Invoke(targetCallsign) is not { IsOnGround: true } target)
            || (Phases.Ground.FollowingPhase.DrivenRouteOf(aircraft) is not { } route)
        )
        {
            return IsGiveWayMet(aircraft, trigger, aircraftLookup);
        }

        GroundConflictDetector.GiveWayRouteVerdict? verdict = GroundConflictDetector.GiveWayRouteVerdictOf(aircraft, target, route);
        // Traffic driving no route is not met by the geometry: nothing shows it has passed.
        bool met = verdict?.Clear ?? (DrivesGiveWayTrafficRoute(target) && IsGiveWayMet(aircraft, trigger, aircraftLookup));
        if (LatchGiveWayJudgement(trigger, met, verdict?.Junction.NodeId))
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "Queued GIVEWAY for {Callsign} behind {Target}: met={Met}, deciding node {Node}, tail past {TailPast:F0} ft",
                    aircraft.Callsign,
                    targetCallsign,
                    met,
                    verdict?.Junction.NodeId,
                    verdict?.Junction.TailPastFt
                );
            }
        }

        return met;
    }

    private static bool IsDistanceFinalMet(AircraftState aircraft, BlockTrigger trigger)
    {
        if (trigger.DistanceFinalNm is not { } distNm)
        {
            return false;
        }

        RunwayInfo? runway = aircraft.Phases?.AssignedRunway;
        if (runway is null)
        {
            return false;
        }

        double dist = GeoMath.DistanceNm(aircraft.Position, new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude));
        return dist <= distNm;
    }

    /// <summary>
    /// Releases ATC speed restrictions at 5 nm final (7110.65 §5-7-1.b.4): the controller can no longer adjust the
    /// speed, so the explicit assignment is dropped, and with it the controller crossing speeds still on the route, and
    /// the pilot owns the approach speed — but the aircraft must never accelerate with the runway in sight, so the
    /// last-assigned speed is retained as a ceiling (<see cref="ReleaseSpeedAssignmentAtGate"/>). A phase that owns
    /// speed (an active instrument approach, final) clears the ceiling instead of holding it. An aircraft inbound to land
    /// with neither an explicit speed nor a route, and a departure or a go-around, are untouched, and a forced assignment
    /// (SPEEDF / SPEEDN) is exempt so the controller's override persists. Called from Update() after UpdateSpeed(); the
    /// stale ceiling is cleared on go-around (GoAroundPhase.OnStart) so the missed-approach climb is not capped.
    /// </summary>
    private static void AutoCancelSpeedAtFinal(AircraftState aircraft)
    {
        ControlTargets targets = aircraft.Targets;

        // Nothing to release without an explicit speed and with no route a crossing speed could sit on, and a forced
        // assignment is exempt from the gate altogether.
        if (targets.SpeedOverridesFinalGate || (!targets.HasExplicitSpeedCommand && !targets.HasRouteToFly))
        {
            return;
        }

        if (Commands.FlightCommandHandler.FinalGateRunway(aircraft) is not { } runway)
        {
            return;
        }

        // A controller crossing speed on a fix still ahead inside the gate ends here: the pilot flies the approach speed
        // from the gate, and nothing rides on a crossing the controller may no longer adjust.
        bool crossingEnded = CancelControllerCrossingSpeedsInsideFinalGate(aircraft, runway);
        if (!crossingEnded && !targets.HasExplicitSpeedCommand)
        {
            return;
        }

        if (crossingEnded)
        {
            targets.AssignedSpeed = null;
        }

        ReleaseSpeedAssignmentAtGate(aircraft);
    }

    /// <summary>
    /// Drops the ATC speed assignment at the gate so the pilot owns the approach speed, and leaves the aircraft unable to
    /// accelerate: the target goes, and either the phase that owns speed keeps the ceiling cleared or the last-assigned
    /// speed stays as a ceiling at the lower of the existing ceiling, the speed the controller last commanded and the
    /// present IAS.
    /// </summary>
    private static void ReleaseSpeedAssignmentAtGate(AircraftState aircraft)
    {
        // The speed the controller last commanded, read before the assignment is released.
        double reference = aircraft.Targets.TargetSpeed ?? aircraft.Targets.SpeedCeiling ?? aircraft.IndicatedAirspeed;

        aircraft.Targets.TargetSpeed = null;
        aircraft.Targets.HasExplicitSpeedCommand = false;
        aircraft.Targets.SpeedCommandIsControllerIssued = false;
        aircraft.Targets.SpeedMaxHeld = false;
        aircraft.Targets.AssignedSpeedTransmissionId = null;
        aircraft.Targets.SpeedFloor = null;

        // A phase that owns speed (pattern legs, an active instrument approach, final) keeps the aircraft from
        // accelerating on its own — clear the ceiling outright. Otherwise the auto speed schedule would re-accelerate a
        // hand-vectored inbound toward the descent default, so retain the last-assigned speed as a ceiling: the aircraft
        // holds it or eases down to its approach speed but can never speed back up.
        if ((aircraft.Phases?.ActiveApproach is not null) || (aircraft.Phases?.CurrentPhase?.ManagesSpeed == true))
        {
            aircraft.Targets.SpeedCeiling = null;
            return;
        }

        double ceiling = aircraft.Targets.SpeedCeiling is { } existing ? Math.Min(existing, aircraft.IndicatedAirspeed) : aircraft.IndicatedAirspeed;
        aircraft.Targets.SpeedCeiling = Math.Min(reference, ceiling);
    }

    /// <summary>
    /// Ends the controller speeds on the fixes still ahead inside the 5 nm gate: a fix whose crossing speed a controller
    /// set loses the restriction and its stamp, and every controller-marked fix inside the gate loses its speed reverts,
    /// so nothing crosses at a speed the controller may no longer assign and nothing is restored past the gate. A speed
    /// the procedure publishes stays. Returns whether a crossing speed was ended.
    /// </summary>
    private static bool CancelControllerCrossingSpeedsInsideFinalGate(AircraftState aircraft, RunwayInfo runway)
    {
        LatLon threshold = LandingThreshold.Resolve(runway, aircraft.Ground.Layout);
        bool crossingEnded = false;
        foreach (NavigationTarget fix in aircraft.Targets.NavigationRoute)
        {
            if (!IsControllerSetSpeed(fix) || (GeoMath.DistanceNm(fix.Position, threshold) > Commands.FlightCommandHandler.FinalGateNm))
            {
                continue;
            }

            if (fix.SpeedTransmissionId is not null)
            {
                fix.SpeedRestriction = null;
                fix.SpeedTransmissionId = null;
                crossingEnded = true;
            }

            Commands.NavigationCommandHandler.ClearSpeedReverts(fix);
        }

        return crossingEnded;
    }

    private static bool IsRadialIntercepted(AircraftState aircraft, BlockTrigger trigger)
    {
        double bearing = GeoMath.BearingTo(new LatLon(trigger.FixLat!.Value, trigger.FixLon!.Value), aircraft.Position);
        double diff = Math.Abs(NormalizeAngle(bearing - trigger.TrueRadial!.Value));
        return diff < RadialInterceptDeg;
    }

    private static void TrackFrdMiss(AircraftState aircraft, CommandBlock block)
    {
        if (
            block.TriggerMissed
            || block.Trigger?.Type is not BlockTriggerType.ReachFrdPoint
            || !block.Trigger.TargetLat.HasValue
            || !block.Trigger.TargetLon.HasValue
        )
        {
            return;
        }

        double dist = GeoMath.DistanceNm(aircraft.Position, new LatLon(block.Trigger.TargetLat.Value, block.Trigger.TargetLon.Value));

        if (dist < block.TriggerClosestApproach)
        {
            block.TriggerClosestApproach = dist;
        }
        else if (block.TriggerClosestApproach < FrdMissThresholdNm && dist > block.TriggerClosestApproach + FrdMissDepartureNm)
        {
            block.TriggerMissed = true;
            string fixName = block.Trigger.FixName ?? "?";
            string radial = block.Trigger.IssuedRadial?.ToString("D3", CultureInfo.InvariantCulture) ?? "???";
            string distNm = block.Trigger.DistanceNm?.ToString("D3", CultureInfo.InvariantCulture) ?? "???";
            aircraft.PendingWarnings.Add($"Missed condition at {fixName} R{radial} D{distNm} " + $"(closest: {block.TriggerClosestApproach:F1} NM)");
        }
    }

    /// <summary>
    /// Fires a queued block's <see cref="CommandBlock.ApplyAction"/>. Returns <see cref="BlockApplyOutcome.Applied"/> on success.
    /// On failure (<see cref="BlockApplyOutcome.Failed"/>) the remainder of the block's own chain is discarded
    /// (<see cref="CommandQueue.DiscardChainRemainder"/>) — the follow-on instructions were premised
    /// on the failed one — and one warning names both the failure and the discarded blocks. Every
    /// fire-time apply path funnels through here so the abort covers all of them; callers must stop
    /// scanning the (now mutated) queue for the rest of the tick on a failure.
    /// Returns <see cref="BlockApplyOutcome.Deferred"/>, leaving the block unapplied and its chain intact, while the
    /// block waits for its departure's release (<see cref="WaitsForRelease"/>); the next scan retries it.
    /// </summary>
    private static BlockApplyOutcome ApplyBlock(AircraftState aircraft, CommandBlock block)
    {
        if (WaitsForRelease(aircraft, block))
        {
            return BlockApplyOutcome.Deferred;
        }

        block.IsApplied = true;
        CommandBlock? previous = aircraft.Queue.Applying;
        aircraft.Queue.Applying = block;
        CommandResult? result;
        try
        {
            result = block.ApplyAction?.Invoke(aircraft, true);
        }
        finally
        {
            aircraft.Queue.Applying = previous;
        }

        if (result is not null && !result.Success)
        {
            Log.LogWarning("Triggered block failed during apply: {Message}", result.Message);

            // CommandDispatcher.DryRunValidate only validates the first
            // immediately-applied block — deferred blocks reach their handler
            // here at trigger fire time. Surface failures so the RPO sees them
            // in the terminal log rather than having them swallowed. The source text
            // is quoted verbatim: the runway de-padder strips the leading zero from
            // every 0-led token, and in an argument slot where a runway and an
            // altitude compete a de-padded "015" reads back as runway 15.
            string src = !string.IsNullOrEmpty(block.SourceCommandText)
                ? block.SourceCommandText
                : (!string.IsNullOrEmpty(block.Description) ? block.Description : block.NaturalDescription);
            string reason = !string.IsNullOrEmpty(result.Message) ? result.Message : "command failed";
            List<string> discarded = aircraft.Queue.DiscardChainRemainder(block);
            string warning = $"{aircraft.Callsign} {src}: {reason}";
            if (discarded.Count > 0)
            {
                warning += $" — rest of transmission discarded: {string.Join("; ", discarded)}";
            }
            aircraft.PendingWarnings.Add(warning);
            return BlockApplyOutcome.Failed;
        }

        if (result is { Success: true, Message: not null })
        {
            block.NaturalDescription = result.Message;
        }

        foreach (TrackedCommand cmd in block.Commands)
        {
            if (cmd.Type == TrackedCommandType.Immediate)
            {
                cmd.IsComplete = true;
            }
        }

        if (block.Trigger is not null)
        {
            aircraft.PendingNotifications.Add($"[Executing] {ExecutingLine(block)}");
            DiscardFollowUpsSupersededByHeading(aircraft, block);
        }

        // A Ground block whose commands are all Immediate has handed its effect to the running phase at apply and is
        // done, so the passed-prefix trim drops it on the next tick. A no-phase queue passes it through its chain
        // frontier instead.
        block.IsPassed |= PassesAtApply(aircraft, block);

        return BlockApplyOutcome.Applied;
    }

    /// <summary>
    /// Whether an applied block is done the moment it applies: a purely <see cref="CommandDimension.Ground"/> block, every
    /// command of which is <see cref="TrackedCommandType.Immediate"/>, carrying no track command, with a phase active once
    /// it has applied. Such a block hands its effect to that phase and has nothing left to complete — under a phase the
    /// queue never steps its chains, so <see cref="StepChainFrontier"/> would otherwise never pass it. A track-bearing block
    /// is left for the trigger scan that dispatches its track commands, which only visits blocks still in the queue. A tower
    /// clearance carrying a departure heading or altitude (Lateral or Vertical axes) completes through its own phase, and a
    /// block holding a WAIT counts down after apply.
    /// </summary>
    internal static bool PassesAtApply(AircraftState aircraft, CommandBlock block)
    {
        if ((block.Dimensions != CommandDimension.Ground) || block.HasTrackCommand || (aircraft.Phases?.CurrentPhase is null))
        {
            return false;
        }

        foreach (TrackedCommand cmd in block.Commands)
        {
            if (cmd.Type != TrackedCommandType.Immediate)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The "[Executing]" line of a block that just applied. A block held behind a WAIT or WAITD has already done its wait
    /// by the time it fires, so the line names each wait as done and then the payload ("Wait 30 seconds done; executing
    /// Descend and maintain 11000") rather than restating the handler message ("Wait 30 seconds") as the wait starting.
    /// A block with no wait keeps its plain line.
    /// </summary>
    private static string ExecutingLine(CommandBlock block)
    {
        string raw = block.NaturalDescription.Length > 0 ? block.NaturalDescription : block.Description;
        List<string> messages = [.. raw.Split(", ").Where(s => s.Length > 0)];
        List<string> waits = TakeCompletedWaits(block, messages);
        string rest = RunwayIdentifier.ToDisplayDesignator(string.Join(", ", messages));
        if (waits.Count == 0)
        {
            return rest;
        }

        string wait = string.Join(", ", waits);
        return rest.Length > 0 ? $"{wait}; executing {rest}" : wait;
    }

    /// <summary>
    /// Takes each of <paramref name="block"/>'s wait commands out of the joined description
    /// (<paramref name="messages"/>) and returns it as a completed-wait clause ("Wait 30 seconds done"), in command
    /// order. The clause is built from the command's own value, not matched off arbitrary text, so a payload message
    /// that merely happens to contain a wait is left alone.
    /// </summary>
    private static List<string> TakeCompletedWaits(CommandBlock block, List<string> messages)
    {
        List<string> waits = [];
        foreach (ParsedCommand cmd in block.ParsedCommands ?? [])
        {
            if (cmd is not (WaitCommand or WaitDistanceCommand))
            {
                continue;
            }

            string message = CommandDescriber.DescribeNatural(cmd);
            int at = messages.IndexOf(message);
            if (at < 0)
            {
                // The wait goes unnamed only on a block whose description was already rewritten (a restore, or a
                // handler that replaced the message): worth a trace, since the line then reads like the plain case.
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.LogDebug(
                        "Wait message '{WaitMessage}' not found in the applied block's description '{Description}'",
                        message,
                        block.Description
                    );
                }

                continue;
            }

            messages.RemoveAt(at);
            waits.Add($"{message} done");
        }

        return waits;
    }

    /// <summary>
    /// A heading that takes effect from a condition supersedes the other transmissions' pending JRADO, JRADI, JAWY and DEPART
    /// follow-ons as a typed heading does, at the moment it fires: each is dropped with the rest of its transmission's chain,
    /// and one warning names what was dropped.
    /// </summary>
    private static void DiscardFollowUpsSupersededByHeading(AircraftState aircraft, CommandBlock block)
    {
        if (block.IsNavigationFollowUp || !block.Commands.Exists(c => c.Type == TrackedCommandType.Heading))
        {
            return;
        }

        List<string> discarded = aircraft.Queue.DiscardFollowUpsSupersededBy(block);
        if (discarded.Count == 0)
        {
            return;
        }

        string src = !string.IsNullOrEmpty(block.SourceCommandText) ? block.SourceCommandText : block.Description;
        aircraft.PendingWarnings.Add($"{aircraft.Callsign} queue cleared by {src} (lost: {string.Join(", ", discarded)})");
    }

    /// <summary>
    /// A queued block that enters the runway (<see cref="HeldReleaseService.IsRunwayEntryCommand"/>) for a departure held
    /// for release waits in the queue, unapplied, until the release (REL or HFROFF) clears the hold, rather than meeting the
    /// dispatcher's hold-for-release refusal and being dropped with its chain. A takeoff clearance the controller chained or
    /// scheduled is delayed by the hold, never lost. A directly typed CTO is answered by the dispatcher's gate instead, since
    /// it never reaches the queue. The first time a block waits, the RPO is told once.
    /// </summary>
    private static bool WaitsForRelease(AircraftState aircraft, CommandBlock block)
    {
        if ((block.ParsedCommands is not { } parsed) || !parsed.Exists(HeldReleaseService.IsRunwayEntryCommand))
        {
            return false;
        }

        if (aircraft.Ground.HeldForRelease)
        {
            if (!block.WaitingForRelease)
            {
                block.WaitingForRelease = true;
                string desc = RunwayIdentifier.ToDisplayDesignator(block.Description);
                aircraft.PendingNotifications.Add($"{aircraft.Callsign} {desc} waits for the release");
                if (Log.IsEnabled(LogLevel.Debug))
                {
                    Log.LogDebug("{Callsign}: queued {Block} waits for the release", aircraft.Callsign, block.Description);
                }
            }

            return true;
        }

        if (block.WaitingForRelease)
        {
            block.WaitingForRelease = false;
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("{Callsign}: released, queued {Block} resumes", aircraft.Callsign, block.Description);
            }
        }

        return false;
    }

    /// <summary>
    /// Outcome of one <see cref="ApplyBlock"/> or <see cref="ApplyOrCountdownWait"/> attempt. <see cref="Failed"/> means
    /// the block fired and its handler failed — the chain remainder is already discarded and the caller must stop
    /// scanning the mutated queue for the rest of the tick. <see cref="Deferred"/> means the block did not fire because it
    /// waits for its departure's release (<see cref="WaitsForRelease"/>): the queue is untouched, the caller treats it as
    /// an unmet trigger, and a later scan retries it.
    /// </summary>
    private enum BlockApplyOutcome
    {
        WaitCounting,
        Applied,
        Failed,
        Deferred,
    }

    /// <summary>
    /// Applies a triggered block, but first counts down a post-trigger WAIT so the payload fires the
    /// wait's duration <em>after</em> the trigger fires — not on the trigger itself (issue #286).
    /// Returns <see cref="BlockApplyOutcome.WaitCounting"/> while the wait is still counting down. Only
    /// engages for a block that is both triggered and a wait block; a standalone (untriggered) WAIT
    /// keeps applying immediately and counting down as the current block.
    /// </summary>
    private static BlockApplyOutcome ApplyOrCountdownWait(AircraftState aircraft, CommandBlock block, double deltaSeconds)
    {
        if (block.Trigger is not null && block.IsWaitBlock && !CheckWaitComplete(block, aircraft, deltaSeconds))
        {
            return BlockApplyOutcome.WaitCounting;
        }

        return ApplyBlock(aircraft, block);
    }

    /// <summary>
    /// Called when a fix is sequenced from the navigation route or an approach phase.
    /// Scans the command queue for any pending block with a ReachFix trigger matching
    /// the given fix name and fires it immediately. This ensures AT fix triggers work
    /// even when phases are active (where UpdateCommandQueue is normally skipped) and
    /// when turn anticipation sequences the fix at a distance greater than NavArrivalNm.
    /// </summary>
    public static void NotifyFixSequenced(AircraftState aircraft, string fixName)
    {
        CommandQueue queue = aircraft.Queue;
        if (queue.IsComplete)
        {
            return;
        }

        var held = new TransmissionSet(stackalloc int[TransmissionSet.StackCapacity]);
        for (int i = 0; i < queue.Blocks.Count; i++)
        {
            CommandBlock block = queue.Blocks[i];
            if (
                block.IsApplied
                || (block.Trigger is not { Type: BlockTriggerType.ReachFix } trigger)
                || !string.Equals(trigger.FixName, fixName, StringComparison.OrdinalIgnoreCase)
            )
            {
                continue;
            }

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug("[AtFix] {Callsign}: fix {Fix} sequenced from route, firing block {Idx}", aircraft.Callsign, fixName, i);
            }

            if (FireEventTriggeredBlock(aircraft, block, ref held))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Fires a block whose event trigger (a fix sequenced, a ground entity reached) just happened. A triggered WAIT latches
    /// its trigger here but is applied only once its countdown elapses, driven by the per-tick queue update — so the payload
    /// fires n seconds after the event, not on it (issue #286). The blocks of its transmission sequenced after it (`;`)
    /// latch too but must not fire ahead of the wait's payload, so they are held for the per-tick update as well; other
    /// transmissions are not held. Returns true when the apply failed: the chain remainder is already discarded and the
    /// caller stops scanning the mutated queue. A block deferred for its departure's release keeps its latched trigger and
    /// the scan goes on, so a later block on the same event still latches and fires.
    /// </summary>
    private static bool FireEventTriggeredBlock(AircraftState aircraft, CommandBlock block, ref TransmissionSet held)
    {
        block.TriggerMet = true;
        if (block.IsWaitBlock)
        {
            held.Add(block.TransmissionId);
            return false;
        }

        return !held.Contains(block.TransmissionId) && (ApplyBlock(aircraft, block) == BlockApplyOutcome.Failed);
    }

    /// <summary>
    /// Called by <see cref="Phases.Ground.TaxiingPhase"/> on segment transitions and node
    /// arrivals. Scans the command queue for any pending AT ground-entity block whose
    /// node id matches <paramref name="arrivedNodeId"/> or whose taxiway name matches
    /// <paramref name="newTaxiwayName"/> and fires it immediately. Mirrors
    /// <see cref="NotifyFixSequenced"/> — required because <see cref="UpdateCommandQueue"/>
    /// is skipped while a phase is active, and ground aircraft are essentially always in
    /// a phase. Idempotent: already-applied blocks are skipped, so double-calls are safe.
    /// </summary>
    public static void NotifyGroundEntityReached(AircraftState aircraft, int? arrivedNodeId, string? newTaxiwayName)
    {
        if (arrivedNodeId is null && string.IsNullOrEmpty(newTaxiwayName))
        {
            return;
        }

        CommandQueue queue = aircraft.Queue;
        if (queue.IsComplete)
        {
            return;
        }

        var held = new TransmissionSet(stackalloc int[TransmissionSet.StackCapacity]);
        for (int i = 0; i < queue.Blocks.Count; i++)
        {
            CommandBlock block = queue.Blocks[i];
            if (block.IsApplied || !GroundEntityTriggerMatches(block.Trigger, arrivedNodeId, newTaxiwayName))
            {
                continue;
            }

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[AtGround] {Callsign}: ground entity reached (kind={Kind}, node={Node}, taxiway={Taxi}), firing block {Idx}",
                    aircraft.Callsign,
                    block.Trigger?.GroundKind,
                    arrivedNodeId,
                    newTaxiwayName,
                    i
                );
            }

            if (FireEventTriggeredBlock(aircraft, block, ref held))
            {
                return;
            }
        }
    }

    /// <summary>True when an AT ground-entity trigger names the node arrived at or the taxiway just entered.</summary>
    private static bool GroundEntityTriggerMatches(BlockTrigger? trigger, int? arrivedNodeId, string? newTaxiwayName)
    {
        if (trigger is not { Type: BlockTriggerType.AtGroundEntity })
        {
            return false;
        }

        bool nodeMatch = arrivedNodeId.HasValue && (trigger.GroundNodeId == arrivedNodeId.Value);
        return nodeMatch
            || (
                !string.IsNullOrEmpty(newTaxiwayName)
                && !string.IsNullOrEmpty(trigger.GroundTaxiwayName)
                && string.Equals(trigger.GroundTaxiwayName, newTaxiwayName, StringComparison.OrdinalIgnoreCase)
            );
    }

    /// <summary>
    /// Called by <see cref="Phases.PhaseRunner"/> after a phase advances to a new
    /// current phase. If the new phase is a "wait" phase (has at least one
    /// unsatisfied clearance requirement, e.g. HoldingShortPhase waiting on
    /// RunwayCrossing) and the head of a transmission's chain is an untriggered,
    /// unapplied block whose commands the new phase accepts, fire it now. This
    /// lets sequential compounds like <c>TAXI ... ; CTO MRT</c> auto-fire the
    /// second block when the aircraft reaches the hold-short —
    /// <see cref="UpdateCommandQueue"/> early-returns while a phase is active,
    /// and <see cref="ScanTriggeredBlocks"/> stops each chain at its first
    /// untriggered block, so without this hook the queued block would sit
    /// untouched until the next user dispatch.
    ///
    /// We gate on unsatisfied requirements so transient phases (InitialClimb,
    /// pattern legs) don't prematurely fire a queued block intended for after
    /// the phase chain settles into its natural endpoint. Example: in
    /// <c>CTO MR270 014; DCT OAK30NUM</c>, InitialClimbPhase accepts DCT (as
    /// ClearsPhase), but the user means "DCT after the MR270 pattern" — not
    /// "DCT now." InitialClimbPhase has no clearance requirement, so it skips.
    /// HoldingShortPhase has a RunwayCrossing requirement, so TAXI;CTO does fire.
    ///
    /// Idempotent: applied blocks are skipped, so double-calls are safe.
    /// </summary>
    public static void NotifyPhaseAdvanced(AircraftState aircraft)
    {
        CommandQueue queue = aircraft.Queue;
        if (queue.IsComplete)
        {
            return;
        }

        if (aircraft.Phases?.CurrentPhase is not { } currentPhase)
        {
            return;
        }

        // Fire when the aircraft reaches a phase that waits for input (an unsatisfied clearance
        // requirement). Additionally, fire a queued runway-crossing clearance as soon as the
        // aircraft is taxiing again (see the CROSS guard in PhaseAdvanceAccepts): a CROSS block
        // pre-clears an upcoming crossing and is idempotent, so applying it while moving lets
        // "RES; CROSS 28L" clear 28L before arrival instead of installing a transient
        // HoldingShortPhase — and its spurious "holding short" warning — at the runway crossed.
        bool isWaitPhase = false;
        foreach (ClearanceRequirement req in currentPhase.Requirements)
        {
            if (!req.IsSatisfied)
            {
                isWaitPhase = true;
                break;
            }
        }

        bool movingGroundPhase = currentPhase is Phases.Ground.TaxiingPhase or Phases.Ground.CrossingRunwayPhase;
        if (!isWaitPhase && !movingGroundPhase)
        {
            return;
        }

        FireFirstAcceptedChainHead(aircraft, currentPhase, isWaitPhase);
    }

    /// <summary>
    /// Fires the first chain head (a transmission's first unapplied block) the new phase accepts, in queue order; a head it
    /// does not accept leaves its chain queued and the scan moves on to the next chain. Fires at most one block.
    /// </summary>
    private static void FireFirstAcceptedChainHead(AircraftState aircraft, Phase currentPhase, bool isWaitPhase)
    {
        CommandQueue queue = aircraft.Queue;
        var seen = new TransmissionSet(stackalloc int[TransmissionSet.StackCapacity]);
        for (int i = 0; i < queue.Blocks.Count; i++)
        {
            CommandBlock block = queue.Blocks[i];
            if (block.IsApplied || seen.Contains(block.TransmissionId))
            {
                continue;
            }

            seen.Add(block.TransmissionId);
            if (!PhaseAdvanceAccepts(currentPhase, block, isWaitPhase))
            {
                continue;
            }

            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "[PhaseAdvanced] {Callsign}: phase {Phase} accepts queued block {Idx} ({Desc}); firing",
                    aircraft.Callsign,
                    currentPhase.GetType().Name,
                    i,
                    block.Description
                );
            }

            // A failed apply discards the chain remainder inside ApplyBlock, and a block deferred for its departure's
            // release stays queued for the idle scan to retry; this path fires at most one block and returns either
            // way, so no further scan needs guarding here.
            _ = ApplyBlock(aircraft, block);
            return;
        }
    }

    /// <summary>
    /// Whether the new phase takes a chain head: an untriggered block (a triggered one is handled by its own trigger
    /// pathway) whose every command the phase accepts. On a moving (non-wait) ground phase only a runway-crossing
    /// clearance is eagerly applied; other queued blocks (e.g. HOLD) keep waiting for the next hold-short phase so the
    /// aircraft doesn't stop prematurely.
    /// </summary>
    private static bool PhaseAdvanceAccepts(Phase currentPhase, CommandBlock block, bool isWaitPhase)
    {
        if ((block.Trigger is not null) || (block.ParsedCommands is not { Count: > 0 } parsed))
        {
            return false;
        }

        if (!isWaitPhase && !parsed.Exists(c => c is CrossRunwayCommand))
        {
            return false;
        }

        foreach (ParsedCommand cmd in parsed)
        {
            if (currentPhase.CanAcceptCommand(CommandDescriber.ToCanonicalType(cmd)).IsRejected)
            {
                return false;
            }
        }

        return true;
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
