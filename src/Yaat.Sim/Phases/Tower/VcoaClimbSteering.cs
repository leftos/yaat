using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// The geometry and steering of a VCOA's climb in visual conditions over the airport (<see cref="ProcedureLegType.ClimbOverAirport"/>):
/// an orbit of radius R that passes over the airport reference point, so the aircraft never flies farther than 2R from it, with
/// 2R no more than the distance the published VCOA visibility allows (0.869 x the visibility in statute miles); once at the VCOA
/// altitude, a direct to the reference point that ends on the crossing of the field (over a runway, or within 0.5 NM of it), on the
/// published crossing direction within 45 degrees when there is one.
/// </summary>
internal static class VcoaClimbSteering
{
    private static readonly ILogger Log = SimLog.CreateLogger("VcoaClimbSteering");

    /// <summary>Nautical miles per statute mile, to two places as the VCOA ruling gives it.</summary>
    internal const double NmPerSm = 0.869;

    /// <summary>How close to the airport reference point counts as crossing the airport, NM.</summary>
    internal const double CrossingRadiusNm = 0.5;

    /// <summary>How far, in degrees, a track or bearing may lie from a published crossing direction and still count as on it.</summary>
    internal const double CrossingCourseToleranceDeg = 45.0;

    /// <summary>
    /// How far behind the aircraft, in degrees, a steering target must lie before the turn toward it is made in the orbit's direction
    /// rather than the shortest way: a turn back to the orbit or the field. A judgement call, not a published value.
    /// </summary>
    private const double TurnBackDeg = 120.0;

    /// <summary>
    /// The orbit radius: the radius at the true airspeed of the type's climb speed at the VCOA altitude, turning at the standard rate
    /// or, when that would bank more than 30 degrees, at the 30-degree rate (<see cref="VcoaOrbitFit.MaxTurnRate"/>); capped at half of
    /// <paramref name="remainWithinNm"/>, the distance limit, which the aircraft fits by slowing (<see cref="VcoaOrbitFit.CeilingKias"/>).
    /// </summary>
    internal static double OrbitRadiusNm(string aircraftType, AircraftCategory category, double altitudeFt, double remainWithinNm)
    {
        double tasKts = WindInterpolator.IasToTas(AircraftPerformance.ClimbSpeed(aircraftType, category, altitudeFt), altitudeFt);
        double rate = Math.Min(AircraftPerformance.TurnRate(aircraftType, category), VcoaOrbitFit.MaxTurnRate(tasKts));
        return Math.Min(TurnShape.RadiusNm(tasKts, rate), remainWithinNm / 2.0);
    }

    /// <summary>
    /// The orbit's turn direction, in order: the controller's, the one whose orbit lies on the side of the field the aircraft departs
    /// toward when a crossing direction is published (so the orbit crosses that way after the departure), the side of the runway
    /// heading the on-course bearing lies on, else left.
    /// </summary>
    /// <param name="requested">The controller's turn direction; null for none.</param>
    /// <param name="crossingTrue">The published crossing course, true degrees; null for none.</param>
    /// <param name="runwayTrue">The departure runway's true heading; null when the runway is not known.</param>
    /// <param name="onCourseTrue">The true bearing from the field to the first fix after the climb; null when there is none.</param>
    internal static TurnDirection OrbitTurn(TurnDirection? requested, double? crossingTrue, double? runwayTrue, double? onCourseTrue)
    {
        if (requested is { } turn)
        {
            return turn;
        }

        if ((crossingTrue is { } crossing) && (runwayTrue is { } runway))
        {
            return (GeoMath.AbsBearingDifference(runway, crossing + 90.0) <= GeoMath.AbsBearingDifference(runway, crossing - 90.0))
                ? TurnDirection.Right
                : TurnDirection.Left;
        }

        if ((runwayTrue is { } heading) && (onCourseTrue is { } onCourse))
        {
            return (GeoMath.SignedBearingDifference(heading, onCourse) > 0.0) ? TurnDirection.Right : TurnDirection.Left;
        }

        return TurnDirection.Left;
    }

    /// <summary>
    /// The centre of the orbit that passes over <paramref name="arp"/> on <paramref name="trackOverFieldTrue"/>, turning
    /// <paramref name="turn"/>: <paramref name="radiusNm"/> from it, on the side of the turn.
    /// </summary>
    internal static LatLon OrbitCentre(LatLon arp, double radiusNm, TurnDirection turn, double trackOverFieldTrue) =>
        GeoMath.ProjectPoint(arp, new TrueHeading(Normalize(trackOverFieldTrue + Side(turn))), radiusNm);

    /// <summary>
    /// The true track the orbit crosses the field on: the leg's published crossing course, else the aircraft's present track (on
    /// runway heading as the leg starts after the takeoff).
    /// </summary>
    internal static double TrackOverFieldTrue(ProcedureLeg leg, AircraftState aircraft) =>
        (leg.CrossingCourseMagnetic is { } crossing)
            ? new MagneticHeading(crossing).ToTrue(aircraft.Declination).Degrees
            : aircraft.TrueTrack.Degrees;

    /// <summary>
    /// Whether the aircraft leaves the orbit for the field: at or above the leg's altitude, and, when a crossing course is published,
    /// with the bearing to the field within 45 degrees of it.
    /// </summary>
    internal static bool LeavesOrbit(AircraftState aircraft, ProcedureLeg leg, LatLon arp)
    {
        if ((leg.TargetAltitudeFt is not { } target) || (aircraft.Altitude < target))
        {
            return false;
        }

        return (CrossingTrue(leg, aircraft) is not { } crossing)
            || (GeoMath.AbsBearingDifference(GeoMath.BearingTo(aircraft.Position, arp), crossing) <= CrossingCourseToleranceDeg);
    }

    /// <summary>
    /// Steers along the orbit about <paramref name="centre"/>: the tangent heading in the turn's direction, turned toward the centre
    /// in proportion to the distance off the radius (straight at it from twice the radius out, straight away at the centre). The turn
    /// rate is raised above the standard rate when the radius at the present ground speed needs it, but never past the rate of 30
    /// degrees of bank at the present true airspeed, which also caps a standard rate that would bank more: the aircraft flies wide
    /// rather than steeper. It is never written while a controller's turn rate (TRATE) is in force: the orbit is then flown at that rate.
    /// </summary>
    internal static void SteerOrbit(PhaseContext ctx, LatLon centre, double radiusNm, TurnDirection turn)
    {
        LatLon position = ctx.Aircraft.Position;
        double offRadius = Math.Clamp((GeoMath.DistanceNm(position, centre) - radiusNm) / radiusNm, -1.0, 1.0);
        double heading = GeoMath.BearingTo(centre, position) + (Math.Sign(Side(turn)) * (90.0 + (90.0 * offRadius)));
        Steer(ctx, new TrueHeading(Normalize(heading)), turn);
        if (ctx.Targets.HasExplicitTurnRate)
        {
            return;
        }

        double standard = AircraftPerformance.TurnRate(ctx.AircraftType, ctx.Category);
        double needed = standard * TurnShape.RadiusNm(ctx.Aircraft.GroundSpeed, standard) / radiusNm;
        double tasKts = WindInterpolator.IasToTas(ctx.Aircraft.IndicatedAirspeed, ctx.Aircraft.Altitude);
        double rate = Math.Min(Math.Max(needed, standard), VcoaOrbitFit.MaxTurnRate(tasKts));
        ctx.Targets.TurnRateOverride = (rate != standard) ? rate : null;
    }

    /// <summary>
    /// Steers direct to the field at the standard rate, or a controller's turn rate (TRATE) while one is in force, a turn back made in
    /// the orbit's direction.
    /// </summary>
    internal static void SteerToField(PhaseContext ctx, LatLon arp, TurnDirection turn)
    {
        Steer(ctx, new TrueHeading(GeoMath.BearingTo(ctx.Aircraft.Position, arp)), turn);
        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = null;
        }
    }

    /// <summary>
    /// Whether the aircraft crosses the airport now: the field ahead of it (within 90 degrees of its track), within 0.5 NM of the
    /// reference point or over one of <paramref name="airport"/>'s runways, on its track within 45 degrees of a published crossing
    /// course.
    /// </summary>
    internal static bool CrossesField(AircraftState aircraft, ProcedureLeg leg, LatLon arp, string? airport)
    {
        var toField = new TrueHeading(GeoMath.BearingTo(aircraft.Position, arp));
        bool over = (GeoMath.DistanceNm(aircraft.Position, arp) < CrossingRadiusNm) || OverRunway(aircraft.Position, airport);
        bool onCourse =
            (CrossingTrue(leg, aircraft) is not { } crossing)
            || (aircraft.TrueTrack.AbsAngleTo(new TrueHeading(crossing)) <= CrossingCourseToleranceDeg);
        return (aircraft.TrueTrack.AbsAngleTo(toField) < 90.0) && over && onCourse;
    }

    internal static void LogClimbStart(PhaseContext ctx, string airport, ProcedureLeg leg, double radiusNm)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            string fit =
                (VcoaOrbitFit.CeilingKias(ctx, leg) is { } kias) ? string.Create(CultureInfo.InvariantCulture, $", fit ceiling {kias} KIAS") : "";
            Log.LogDebug(
                "[DepartureProcedure] {Callsign}: VCOA climb over {Airport}, {Dir} turns, radius {R:F1}nm, to {Alt:F0}ft{Fit}",
                ctx.Aircraft.Callsign,
                airport,
                leg.Turn,
                radiusNm,
                leg.TargetAltitudeFt,
                fit
            );
        }
    }

    internal static void LogCrossing(PhaseContext ctx, string airport)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.LogDebug(
                "[DepartureProcedure] {Callsign}: VCOA at {Alt:F0}ft, crossing {Airport}",
                ctx.Aircraft.Callsign,
                ctx.Aircraft.Altitude,
                airport
            );
        }
    }

    private static double? CrossingTrue(ProcedureLeg leg, AircraftState aircraft) =>
        (leg.CrossingCourseMagnetic is { } crossing) ? new MagneticHeading(crossing).ToTrue(aircraft.Declination).Degrees : null;

    /// <summary>Whether <paramref name="position"/> lies over one of the airport's runways, within half its width of the centreline.</summary>
    private static bool OverRunway(LatLon position, string? airport)
    {
        if (string.IsNullOrEmpty(airport))
        {
            return false;
        }

        foreach (RunwayInfo runway in NavigationDatabase.Instance.GetRunways(airport))
        {
            var end1 = new LatLon(runway.Lat1, runway.Lon1);
            double alongFt = GeoMath.AlongTrackDistanceNm(position, end1, runway.TrueHeading1) * GeoMath.FeetPerNm;
            double acrossFt = Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, end1, runway.TrueHeading1)) * GeoMath.FeetPerNm;
            if ((alongFt >= 0.0) && (alongFt <= runway.PavementLengthFt) && (acrossFt <= runway.WidthFt / 2.0))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Sets the heading, the turn toward it made in the orbit's direction when it lies behind the aircraft.</summary>
    private static void Steer(PhaseContext ctx, TrueHeading target, TurnDirection turn)
    {
        ctx.Targets.TargetTrueHeading = target;
        ctx.Targets.PreferredTurnDirection = (ctx.Aircraft.TrueHeading.AbsAngleTo(target) > TurnBackDeg) ? turn : null;
    }

    /// <summary>The bearing offset from the field to the orbit's centre: 90 degrees right of the track for right turns, left for left.</summary>
    private static double Side(TurnDirection turn) => (turn == TurnDirection.Right) ? 90.0 : -90.0;

    private static double Normalize(double degrees) => ((degrees % 360.0) + 360.0) % 360.0;
}
