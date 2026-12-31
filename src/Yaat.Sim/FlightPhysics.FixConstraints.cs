using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim;

/// <summary>Applies the speed and altitude constraints of the route fixes and resolves climb-via and between restrictions.</summary>
public static partial class FlightPhysics
{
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

        Log.SpeedFixSpeedRestrictionKtIs(aircraft.Callsign, restrictionKts, fas);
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
    /// The altitude a climb via flies to now (7110.65 4-5-7.h.10 NOTEs; AIM 5-2-9 Examples 6-7): the top it flies to
    /// (<see cref="FlownClimbViaTopFt(AircraftState)"/>), lowered by the lowest ceiling on a route fix still ahead — an
    /// at, an at-or-below, or the upper bound of a between restriction. An at-or-above restriction is never the target:
    /// the climb to the top altitude meets it. An aircraft already above that, and below the clearance's top
    /// (<see cref="AircraftProcedure.ClimbViaTargetFt"/>), holds its altitude, since a via clearance never commands a
    /// descent: past a floor that held it above a lower filed cruise, it stays where it is. Null when no climb via is in force.
    /// </summary>
    internal static double? ClimbViaAltitude(AircraftState aircraft)
    {
        if ((aircraft.Procedure.ClimbViaTargetFt is not { } clearedTop) || (FlownClimbViaTopFt(aircraft) is not { } top))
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

        return Math.Max(target, Math.Min(clearedTop, aircraft.Altitude));
    }

    /// <summary>
    /// The top a climb via flies to: its top (<see cref="AircraftProcedure.ClimbViaTargetFt"/>) capped at a lower filed
    /// climb-via cap (<see cref="AircraftState.ClimbViaCruiseCapFt"/>), never below the highest floor still ahead and in
    /// force (<see cref="HighestFloorAheadFt"/>), by <see cref="CappedClimbViaTopFt"/>. Null when no climb via is in force.
    /// </summary>
    internal static int? FlownClimbViaTopFt(AircraftState aircraft)
    {
        if (aircraft.Procedure.ClimbViaTargetFt is not { } top)
        {
            return null;
        }

        if ((aircraft.ClimbViaCruiseCapFt is not { } cruise) || (cruise >= top))
        {
            return top;
        }

        return CappedClimbViaTopFt(top, cruise, HighestFloorAheadFt(aircraft));
    }

    /// <summary>
    /// The one rule for the top a climb via flies to: the lesser of the clearance's top
    /// <paramref name="topFt"/> and the filed cruise <paramref name="cruiseFt"/>, never below <paramref name="floorFt"/>, the
    /// highest floor still ahead, and never above the top. With no filed cruise the top, uncapped.
    /// </summary>
    internal static int CappedClimbViaTopFt(int topFt, int? cruiseFt, int? floorFt) =>
        (cruiseFt is { } cruise) ? Math.Min(topFt, Math.Max(cruise, floorFt ?? cruise)) : topFt;

    /// <summary>
    /// The top a reader that runs once (an OC that ends the SID, the via's end, a check-in) names or assigns under a climb
    /// via: the top flown (<see cref="FlownClimbViaTopFt(AircraftState)"/>), or, for an aircraft already above it and below
    /// the clearance's top (<see cref="AircraftProcedure.ClimbViaTargetFt"/>), present altitude rounded to the nearest
    /// 100 ft, so it never names or assigns a descent. The per-tick target (<see cref="ClimbViaAltitude"/>) keeps its
    /// unrounded hold. Null when no climb via is in force.
    /// </summary>
    internal static int? HeldClimbViaTopFt(AircraftState aircraft)
    {
        if ((aircraft.Procedure.ClimbViaTargetFt is not { } clearedTop) || (FlownClimbViaTopFt(aircraft) is not { } flown))
        {
            return null;
        }

        int present = (int)(Math.Round(aircraft.Altitude / 100.0, MidpointRounding.AwayFromZero) * 100);
        return Math.Max(flown, Math.Min(clearedTop, present));
    }

    /// <summary>
    /// The highest floor still ahead and in force (<see cref="AltitudeRestrictionInForce.Floor"/>,
    /// <see cref="AltitudeRestrictionInForce.IsInForce"/>), published or a controller's crossing: on the departure procedure
    /// phase's coded legs from the active one, then on the pending route of the current departure phase
    /// (<see cref="Phases.Tower.IPendingDepartureRoute"/>, the initial climb's included) past the coded legs already flown,
    /// then on the live route. Null with none.
    /// </summary>
    private static int? HighestFloorAheadFt(AircraftState aircraft)
    {
        int? highest = null;
        if (aircraft.Phases?.CurrentPhase is Phases.Tower.IPendingDepartureRoute { PendingRoute: { } pending } departure)
        {
            var procedure = departure as Phases.Tower.DepartureProcedurePhase;
            highest = HighestCodedLegFloorFt(aircraft, procedure);
            foreach (NavigationTarget fix in pending)
            {
                if ((procedure is null) || !CodedFixFlown(procedure, fix.Name))
                {
                    highest = HigherFloor(aircraft, fix.AltitudeRestriction, highest);
                }
            }
        }

        foreach (NavigationTarget fix in aircraft.Targets.NavigationRoute)
        {
            highest = HigherFloor(aircraft, fix.AltitudeRestriction, highest);
        }

        return highest;
    }

    /// <summary>The highest floor in force on <paramref name="procedure"/>'s coded legs from the active one; null with none or no phase.</summary>
    private static int? HighestCodedLegFloorFt(AircraftState aircraft, Phases.Tower.DepartureProcedurePhase? procedure)
    {
        int? highest = null;
        for (int i = procedure?.ActiveLegIndex ?? 0; (procedure is not null) && (i < procedure.Legs.Count); i++)
        {
            highest = HigherFloor(aircraft, procedure.Legs[i].AltitudeRestriction, highest);
        }

        return highest;
    }

    /// <summary>Whether <paramref name="fixName"/> is the fix of a coded leg before the active one.</summary>
    private static bool CodedFixFlown(Phases.Tower.DepartureProcedurePhase procedure, string fixName)
    {
        int flown = Math.Min(procedure.ActiveLegIndex, procedure.Legs.Count);
        for (int i = 0; i < flown; i++)
        {
            if (string.Equals(procedure.Legs[i].FixName, fixName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The higher of <paramref name="highest"/> and the floor of <paramref name="restriction"/> when it is in force.</summary>
    private static int? HigherFloor(AircraftState aircraft, CifpAltitudeRestriction? restriction, int? highest)
    {
        if (
            (restriction is null)
            || (AltitudeRestrictionInForce.Floor(restriction) is not { } floor)
            || !AltitudeRestrictionInForce.IsInForce(aircraft, restriction)
        )
        {
            return highest;
        }

        return Math.Max(highest ?? floor, floor);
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
        // (7110.65 4-5-7.h.10; AIM 5-2-9.h.6(c) NOTE 5). While the SID's coded legs fly the aircraft they hold their own route off the
        // live one and keep the interim CTO altitude behind the via, so the top is theirs to hold until they hand over.
        bool legsOwnAltitude = aircraft.Phases?.CurrentPhase is not Phases.Tower.DepartureProcedurePhase;
        if (legsOwnAltitude && !aircraft.Targets.HasRouteToFly && (Math.Abs(aircraft.Altitude - climbVia) <= ClimbViaTopReachedToleranceFt))
        {
            // Read before the via is cleared: the top flown, or the altitude held above it, as a round value.
            double held = HeldClimbViaTopFt(aircraft) ?? climbVia;
            aircraft.Procedure.ClimbViaTargetFt = null;
            aircraft.Procedure.ClimbViaTransmissionId = null;
            aircraft.Procedure.SidViaMode = false;
            aircraft.Procedure.ClimbViaTopFromTdls = false;
            aircraft.Procedure.SidViaCeiling = null;
            aircraft.Procedure.ActiveSidId = null;
            aircraft.Procedure.DepartureRunway = null;
            // The top is where the aircraft stays: the assigned altitude keeps it there for anything that rebuilds the
            // target from it after the via is gone.
            aircraft.Targets.AssignedAltitude = held;
        }

        return true;
    }

    /// <summary>
    /// Whether a climb via is still in force below its top altitude: the route ending does not end it, since the top may lie
    /// above a ceiling on the route's last fix.
    /// </summary>
    private static bool ClimbViaInForceBelowTop(AircraftState aircraft) =>
        (aircraft.Procedure.ClimbViaTargetFt is { } top) && (aircraft.Altitude < top - ClimbViaTopReachedToleranceFt);
}

internal static partial class FlightPhysicsFixConstraintsLog
{
    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "[Speed] {Callsign}: fix speed restriction {Restr:F0}kt is below final-approach speed {Fas:F0}kt — clamping (check CIFP data)"
    )]
    internal static partial void SpeedFixSpeedRestrictionKtIs(this ILogger logger, string callsign, double restr, double fas);
}
