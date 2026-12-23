using Microsoft.Extensions.Logging;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim;

/// <summary>Plans speed changes ahead of the speed restrictions on the route.</summary>
public static partial class FlightPhysics
{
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

        Log.IsOffTheRouteItsKt(aircraft.Callsign, fix.Name, targetKts);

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

    private static void LogMachHandOverEnding(AircraftState aircraft, double mach, double constraintSpeed, double target) =>
        Log.MachEndsForTheKtCrossing(aircraft.Callsign, mach, constraintSpeed, aircraft.Altitude, target);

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
}

internal static partial class FlightPhysicsSpeedPlanningLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: {Fix} is off the route; its {Speed:F0} kt applies at once")]
    internal static partial void IsOffTheRouteItsKt(this ILogger logger, string callsign, string fix, double speed);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: Mach {Mach:F2} ends for the {Speed:F0} kt crossing at {Altitude:F0} ft, targeting {Target:F0} kt"
    )]
    internal static partial void MachEndsForTheKtCrossing(
        this ILogger logger,
        string callsign,
        double mach,
        double speed,
        double altitude,
        double target
    );
}
