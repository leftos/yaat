using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Airspace;

namespace Yaat.Sim;

/// <summary>Steps the airspeed toward its goal within the speed limits and advances the aircraft position.</summary>
public static partial class FlightPhysics
{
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

    /// <summary>
    /// The velocity over the ground (knots, north and east) and the track it makes good for <paramref name="aircraft"/>
    /// airborne on <paramref name="heading"/>: its true airspeed on that heading plus the wind it flies in.
    /// </summary>
    internal static (double NorthKts, double EastKts, TrueHeading Track) AirborneGroundVector(AircraftState aircraft, TrueHeading heading)
    {
        double tasKts = WindInterpolator.IasToTas(aircraft.IndicatedAirspeed, aircraft.Altitude);
        double headingRad = heading.Degrees * DegToRad;

        double northKts = tasKts * Math.Cos(headingRad) + aircraft.WindComponents.N;
        double eastKts = tasKts * Math.Sin(headingRad) + aircraft.WindComponents.E;

        double trackDeg = Math.Atan2(eastKts, northKts) * (180.0 / Math.PI);
        if (trackDeg < 0)
        {
            trackDeg += 360.0;
        }

        return (northKts, eastKts, new TrueHeading(trackDeg));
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

        // Cache wind on the ground too: motion there is wheel-driven (along the wheels, no
        // vector sum), but the takeoff roll's rotation gate and the touchdown frame flip
        // read AircraftState.HeadwindKts from this cache. On the ground the wind is the
        // METAR surface layer (the layers without a position), or the airport's own in weather
        // that flies its stations' winds; airborne it is sampled at the aircraft's position,
        // from the GFS grid's column there when the weather carries one.
        var at = new WindSamplePoint(pos, aircraft.Declination);
        aircraft.WindComponents = aircraft.IsOnGround
            ? WindInterpolator.GetGroundWindComponents(weather, at, aircraft.Altitude, simTimeSeconds, windPhaseSeconds)
            : WindInterpolator.GetWindComponents(weather, at, aircraft.Altitude, simTimeSeconds, windPhaseSeconds);

        if (aircraft.IsOnGround)
        {
            // Enforce ground conflict speed limit before computing displacement.
            double iasBeforeLimit = aircraft.IndicatedAirspeed;
            if (aircraft.Ground.SpeedLimit is { } limit && aircraft.IndicatedAirspeed > limit)
            {
                aircraft.IndicatedAirspeed = limit;
            }

            double speedNmPerSec = aircraft.IndicatedAirspeed / 3600.0;
            TrueHeading track = GroundTrack(aircraft);
            double moveDir = aircraft.Ground.PushbackTrueHeading?.Degrees ?? track.Degrees;
            double headingRad = moveDir * DegToRad;

            double dLat = speedNmPerSec * deltaSeconds * Math.Cos(headingRad) / NmPerDegLat;
            double dLon = speedNmPerSec * deltaSeconds * Math.Sin(headingRad) / (NmPerDegLat * Math.Cos(latRad));
            aircraft.Position = new LatLon(pos.Lat + dLat, pos.Lon + dLon);

            // On the ground: Track follows Heading directly (GS is derived from IAS), but for a crab still being taken out.
            aircraft.TrueTrack = track;

            if ((aircraft.Ground.SpeedLimit is { } activeLimit) && Log.IsEnabled(LogLevel.Debug))
            {
                Log.GroundLimitTPhaseIasKt(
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
            (double gsNKts, double gsEKts, TrueHeading track) = AirborneGroundVector(aircraft, aircraft.TrueHeading);
            aircraft.TrueTrack = track;

            // Displace using the full ground speed vector.
            double dLat = (gsNKts / 3600.0) * deltaSeconds / NmPerDegLat;
            double dLon = (gsEKts / 3600.0) * deltaSeconds / (NmPerDegLat * Math.Cos(latRad));
            aircraft.Position = new LatLon(pos.Lat + dLat, pos.Lon + dLon);
        }
    }
}

internal static partial class FlightPhysicsSpeedAndPositionLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[Ground.Limit] t={Time:F2} {Callsign}: phase={Phase}, ias {Before:F2}->{After:F2}kt, limit={Limit:F2}kt, moved {MovedFt:F2}ft in {Delta:F2}s"
    )]
    internal static partial void GroundLimitTPhaseIasKt(
        this ILogger logger,
        double time,
        string callsign,
        string phase,
        double before,
        double after,
        double limit,
        double movedFt,
        double delta
    );
}
