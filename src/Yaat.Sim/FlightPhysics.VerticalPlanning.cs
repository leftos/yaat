using Microsoft.Extensions.Logging;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim;

/// <summary>Plans descents and climbs against the altitude restrictions ahead on the route.</summary>
public static partial class FlightPhysics
{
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
                BoundCrossingRate(
                    feetToBound,
                    leg.SequencingDistNm,
                    aircraft.GroundSpeed,
                    leg.StandardRate,
                    PlannedClimbMaxRate(aircraft, leg.StandardRate)
                )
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

        double maxRateFpm = PlannedClimbMaxRate(aircraft, leg.StandardRate);
        return NeededClimbRate(Math.Min(floorFt, t) - aircraft.Altitude, leg.SequencingDistNm, aircraft.GroundSpeed, maxRateFpm);
    }

    /// <summary>
    /// The fastest climb rate the climb planner plans: twice <paramref name="standardRate"/>, or
    /// <see cref="AircraftPerformance.DecayingClimbRateHeadroom"/> times it for a type whose climb rate decays to its ceiling
    /// (<see cref="AircraftPerformance.DecaysToCeiling(string)"/>), which climbs no faster than it can at its present altitude.
    /// </summary>
    private static double PlannedClimbMaxRate(AircraftState aircraft, double standardRate) =>
        standardRate * (AircraftPerformance.DecaysToCeiling(aircraft.AircraftType) ? AircraftPerformance.DecayingClimbRateHeadroom : 2.0);

    /// <summary>
    /// The climb rate that covers <paramref name="altDelta"/> where the fix sequences, capped at <paramref name="maxRateFpm"/>
    /// (<see cref="PlannedClimbMaxRate"/>); no minimum, so a gentle rate if there is plenty of distance. Almost at the sequencing
    /// point the time is floored at one physics tick: on track the required rate holds steady and arrives on the last tick,
    /// never steepening into the level-off. Null when nothing is left to climb.
    /// </summary>
    private static double? NeededClimbRate(double altDelta, double sequencingDistNm, double groundSpeedKts, double maxRateFpm) =>
        NeededRate(altDelta, sequencingDistNm, groundSpeedKts, maxRateFpm);

    /// <summary>
    /// The rate magnitude that covers <paramref name="altDelta"/> where the fix sequences, capped at
    /// <paramref name="maxRateFpm"/>; the shared formula of <see cref="NeededClimbRate"/> (<see cref="PlannedClimbMaxRate"/>) and the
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
            Log.PastClimbResumesTo(aircraft.Callsign, sequenced.Name, climbTo);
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
            Log.PastDescentResumesTo(aircraft.Callsign, sequenced.Name, descendTo);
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
}

internal static partial class FlightPhysicsVerticalPlanningLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: past {Fix}, climb resumes to {Target}")]
    internal static partial void PastClimbResumesTo(this ILogger logger, string callsign, string fix, double target);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: past {Fix}, descent resumes to {Target}")]
    internal static partial void PastDescentResumesTo(this ILogger logger, string callsign, string fix, double target);
}
