using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airspace;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim;

/// <summary>Computes the regulatory, terminal-area, envelope, SMAX and Mach hand-over speed limits.</summary>
public static partial class FlightPhysics
{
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
            Log.SlowingToKIASFor10000(aircraft.Callsign, lead.CapKts, aircraft.Altitude, aircraft.IndicatedAirspeed, lead.RateFpm);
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
                Log.SMAXHoldsMachAtFt(aircraft.Callsign, smaxMach, aircraft.Altitude);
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
            Log.SMAXHoldsKtAtFt(aircraft.Callsign, assigned, aircraft.Altitude);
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

    private static void LogMachHandedOver(AircraftState aircraft, double mach, double handOverKts) =>
        Log.MachHandedOverToKtAt(aircraft.Callsign, mach, handOverKts, aircraft.Altitude);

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
}

internal static partial class FlightPhysicsSpeedLimitsLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "{Callsign}: slowing to {Cap:F0} KIAS for 10,000 ft from {Altitude:F0} ft (IAS {Ias:F1}, {Rate:F0} fpm)"
    )]
    internal static partial void SlowingToKIASFor10000(this ILogger logger, string callsign, double cap, double altitude, double ias, double rate);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: SMAX holds Mach {Mach:F2} at {Altitude:F0} ft")]
    internal static partial void SMAXHoldsMachAtFt(this ILogger logger, string callsign, double mach, double altitude);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: SMAX holds {Speed:F0} kt at {Altitude:F0} ft")]
    internal static partial void SMAXHoldsKtAtFt(this ILogger logger, string callsign, double speed, double altitude);

    [LoggerMessage(Level = LogLevel.Debug, Message = "{Callsign}: Mach {Mach:F2} handed over to {Speed:F0} kt at {Altitude:F0} ft")]
    internal static partial void MachHandedOverToKtAt(this ILogger logger, string callsign, double mach, double speed, double altitude);
}
