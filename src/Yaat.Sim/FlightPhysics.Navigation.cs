using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Approach;
using Yaat.Sim.Pilot;

namespace Yaat.Sim;

/// <summary>Steers the aircraft along its navigation route: fix sequencing, fly-by turn anticipation, and the route end and clearance limit.</summary>
public static partial class FlightPhysics
{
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
        bool recordsCrossedSpeed = IsOfTheProcedureHoldingCrossedSpeeds(aircraft, sequenced);
        route.RemoveAt(0);
        aircraft.Targets.RecordSequencedFix(sequenced);

        // Note the directs that finish at this fix, then fire any AT fix triggers in the command queue for it. The
        // clearance-limit direct is not a fix the controller cleared: reaching the airport finishes no direct, fires no
        // trigger and releases no via bound.
        if (!sequenced.IsClearanceLimitDirect)
        {
            aircraft.Queue.MarkReachedFix(sequenced.Name, route.Select(t => t.Name));
            NotifyFixSequenced(aircraft, sequenced.Name);
        }

        RestoreAltitudePastFix(aircraft, sequenced, route);
        ApplySpeedPastFix(aircraft, sequenced, route, viaPublishedSpeed, recordsCrossedSpeed);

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
    /// (<see cref="PublishCrossedSpeedBound"/>). The published speed is remembered only when
    /// <paramref name="recordsCrossedSpeed"/> (<see cref="IsOfTheProcedureHoldingCrossedSpeeds"/>).
    /// </summary>
    private static void ApplySpeedPastFix(
        AircraftState aircraft,
        NavigationTarget sequenced,
        List<NavigationTarget> route,
        CifpSpeedRestriction? viaPublishedSpeed,
        bool recordsCrossedSpeed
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

        if (recordsCrossedSpeed && (controllerCrossingEnds || !IsControllerSetSpeed(sequenced)))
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
        // A hold flies the holding phase's speed and an arrival inside the final approach fix or 5 nm final, whichever is
        // closer, its approach speed (7110.65 §5-7-1.b.4):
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
            Log.MachRestoredPastAsKtAt(aircraft.Callsign, mach, sequenced.Name, ias, aircraft.Altitude);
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
    /// Whether the published speed at <paramref name="fix"/> is one the procedure in force holds past it. With a SID and a
    /// STAR both active the last crossed speed is read as the STAR's, so only a fix of the STAR counts; with one procedure
    /// active every fix does. Read while the fix is on the route
    /// (<see cref="Commands.NavigationCommandHandler.ActiveStarHoldsFix"/>).
    /// </summary>
    private static bool IsOfTheProcedureHoldingCrossedSpeeds(AircraftState aircraft, NavigationTarget fix) =>
        (aircraft.Procedure.ActiveSidId is null)
        || (aircraft.Procedure.ActiveStarId is null)
        || Commands.NavigationCommandHandler.ActiveStarHoldsFix(aircraft, fix.Name);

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
    /// holding speed (AIM 5-3-8.d).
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
    /// on crossing it (AIM 5-3-8.c): no approach clearance pending, no active military route, and nothing in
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
        Log.HoldingOverAtTheClearanceLimit(aircraft.Callsign, clearanceLimit.Name, phase.InboundCourse, phase.LegLength);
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
            Log.RouteEndedAtNoDirectTo(aircraft.Callsign, sequenced.Name, aircraft.ClearedDestination, refusal ?? "no airport position");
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
    /// phase other than the departure climb (an approach, pattern or hold owns its route), a departure procedure climbing in its
    /// holding pattern (<see cref="Phases.Tower.DepartureProcedurePhase.InClimbHold"/>: the hold owns it), or an assigned heading.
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

        if (
            aircraft.Phases?.CurrentPhase
            is { } phase
                and (
                    not (Phases.Tower.InitialClimbPhase or Phases.Tower.DepartureProcedurePhase)
                    or Phases.Tower.DepartureProcedurePhase { InClimbHold: true }
                )
        )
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
        // ceiling applied only up to the fix, and the climb goes on to the top altitude (AIM 5-2-9.h.6(c) NOTE 5; P/CG TOP ALTITUDE;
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
}

internal static partial class FlightPhysicsNavigationLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: Mach {Mach:F2} restored past {Fix} as {Speed:F0} kt at {Altitude:F0} ft")]
    internal static partial void MachRestoredPastAsKtAt(this ILogger logger, string callsign, double mach, string fix, double speed, double altitude);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: holding over {Airport} at the clearance limit, inbound {Course:000} true, {Leg} min legs"
    )]
    internal static partial void HoldingOverAtTheClearanceLimit(this ILogger logger, string callsign, string airport, int course, double leg);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: route ended at {Fix}, no direct to cleared destination '{Destination}': {Reason}")]
    internal static partial void RouteEndedAtNoDirectTo(this ILogger logger, string callsign, string fix, string destination, string reason);
}
