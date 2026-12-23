using System.Globalization;
using Microsoft.Extensions.Logging;
using Yaat.Sim.Data;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// The geometry and steering of a VCOA's climb in visual conditions over the airport (<see cref="ProcedureLegType.ClimbOverAirport"/>):
/// an orbit of radius R that passes over the airport reference point, so the aircraft never flies farther than 2R from it, with
/// 2R no more than the VCOA's distance limit (its published remain-within, else 0.869 x the visibility in statute miles); once at the VCOA
/// altitude, a direct to the reference point that ends on the crossing of the field (over a runway, or within 0.5 NM of it), on the
/// published crossing direction within 45 degrees when there is one. A turn radius too wide for a direct turn onto the field makes
/// the aircraft extend on its present heading until the field lies clear of the turn circle, then turn back to it.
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
    /// Whether a leg is a VCOA's crossing of a navaid or fix off the field: a direct-to-fix leg that carries the published course
    /// the fix is crossed on (<see cref="ProcedureLeg.CrossingCourseMagnetic"/>), flown by <see cref="SteerToCrossing"/>.
    /// </summary>
    internal static bool IsVcoaCrossing(ProcedureLeg leg) => (leg.Type == ProcedureLegType.DirectToFix) && (leg.CrossingCourseMagnetic is not null);

    /// <summary>
    /// How far, in degrees, the bearing to a VCOA's crossing fix may lie from the published course after it for the aircraft to fly
    /// direct to the fix (<see cref="SteerToCrossing"/>) rather than position first. A judgement call, not a
    /// published value.
    /// </summary>
    internal const double CrossingSetUpToleranceDeg = 30.0;

    /// <summary>
    /// How many turn radii, at the ground speed and the standard rate, before the crossing fix on its course line the positioning
    /// point lies (<see cref="SteerToCrossing"/>). A judgement call, not a published value.
    /// </summary>
    internal const double CrossingSetUpTurnRadii = 4.0;

    /// <summary>
    /// The least distance, NM, before the crossing fix on its course line the positioning point lies (<see cref="SteerToCrossing"/>).
    /// A judgement call, not a published value.
    /// </summary>
    internal const double CrossingSetUpMinNm = 2.0;

    /// <summary>
    /// How far behind the aircraft, in degrees, a steering target must lie before the turn toward it is made in the orbit's direction
    /// rather than the shortest way: a turn back to the orbit or the field. A judgement call, not a published value.
    /// </summary>
    private const double TurnBackDeg = 120.0;

    /// <summary>
    /// How much farther than the turn radius from the turn's centre the field may lie for the turn onto it, NM: while the field lies
    /// within this of the centre the aircraft extends on its present heading before turning back. A judgement call from the aviation
    /// consult, not a published value.
    /// </summary>
    private const double ExtendMarginNm = 0.1;

    /// <summary>
    /// How far off its commanded target heading the aircraft's heading may be, in degrees, for a turn commanded on an earlier tick to
    /// count as still in progress. A judgement call, not a published value.
    /// </summary>
    private const double HoldToleranceDeg = 1.0;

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
    /// Steers to the field: while the field lies inside the turn circle (the centre the ground-speed radius at the commanded turn rate
    /// — the standard rate, capped at 30 degrees of bank at the present true airspeed, or a controller's TRATE — square to the track
    /// on the field's side), the aircraft holds its present heading to extend; once clear, it turns direct to the field, toward the
    /// side the field lies on, a turn back beyond 120 degrees made that way. The circle test is narrower once a turn the field steering
    /// commanded on an earlier tick is still in progress, so a turn started runs to its end; on the tick the aircraft leaves the orbit
    /// (<paramref name="leftOrbitThisTick"/>) no such turn exists, whatever target the orbit left. The turn rate override is set to
    /// the capped rate when it differs from the standard rate, and never while a controller's turn rate (TRATE) is in force.
    /// </summary>
    internal static void SteerToField(PhaseContext ctx, LatLon arp, TurnDirection turn, bool leftOrbitThisTick)
    {
        double standard = AircraftPerformance.TurnRate(ctx.AircraftType, ctx.Category);
        double rate = FieldSteeringRate(ctx, standard);
        double bearingToArp = GeoMath.BearingTo(ctx.Aircraft.Position, arp);
        bool right = FieldOnRight(ctx.Aircraft.TrueTrack.Degrees, bearingToArp, turn);
        bool turning =
            (!leftOrbitThisTick)
            && (ctx.Targets.TargetTrueHeading is { } commanded)
            && (ctx.Aircraft.TrueHeading.AbsAngleTo(commanded) > HoldToleranceDeg);
        if (FieldInsideTurnCircle(ctx, arp, rate, right, turning))
        {
            ctx.Targets.TargetTrueHeading = ctx.Aircraft.TrueHeading;
            ctx.Targets.PreferredTurnDirection = null;
        }
        else
        {
            var field = new TrueHeading(bearingToArp);
            ctx.Targets.TargetTrueHeading = field;
            ctx.Targets.PreferredTurnDirection =
                (ctx.Aircraft.TrueHeading.AbsAngleTo(field) > TurnBackDeg) ? (right ? TurnDirection.Right : TurnDirection.Left) : null;
        }

        if (!ctx.Targets.HasExplicitTurnRate)
        {
            ctx.Targets.TurnRateOverride = (rate != standard) ? rate : null;
        }
    }

    /// <summary>
    /// Whether the aircraft crosses the airport this tick: the field ahead at the start of the tick (within 90 degrees of the track),
    /// the track flown during the tick (from the position one tick back at the ground speed, to the present one) within 0.5 NM of the
    /// reference point or the present position over one of <paramref name="airport"/>'s runways, on the track within 45 degrees of a
    /// published crossing course.
    /// </summary>
    internal static bool CrossesField(AircraftState aircraft, ProcedureLeg leg, LatLon arp, string? airport, double deltaSeconds)
    {
        LatLon start = GeoMath.ProjectPoint(
            aircraft.Position,
            new TrueHeading(Normalize(aircraft.TrueTrack.Degrees + 180.0)),
            aircraft.GroundSpeed * deltaSeconds / 3600.0
        );
        bool over = (DistanceToSegmentNm(arp, start, aircraft.Position) < CrossingRadiusNm) || OverRunway(aircraft.Position, airport);
        bool ahead = aircraft.TrueTrack.AbsAngleTo(new TrueHeading(GeoMath.BearingTo(start, arp))) < 90.0;
        bool onCourse =
            (CrossingTrue(leg, aircraft) is not { } crossing)
            || (aircraft.TrueTrack.AbsAngleTo(new TrueHeading(crossing)) <= CrossingCourseToleranceDeg);
        return ahead && over && onCourse;
    }

    /// <summary>
    /// Steers a VCOA's crossing leg (<see cref="IsVcoaCrossing"/>) to cross <paramref name="fix"/> on the published course: lined up
    /// (<see cref="LinedUp"/>), it flies direct to the fix; otherwise to the positioning point on the course line before the fix,
    /// <see cref="SetUpDistanceNm"/> back from it. Decided afresh each tick, with no saved state.
    /// </summary>
    internal static void SteerToCrossing(PhaseContext ctx, ProcedureLeg leg, LatLon fix)
    {
        LatLon target =
            (CrossingTrue(leg, ctx.Aircraft) is { } course) && (!LinedUp(ctx.Aircraft, fix, course))
                ? GeoMath.ProjectPoint(fix, new TrueHeading(Normalize(course + 180.0)), SetUpDistanceNm(ctx))
                : fix;
        ctx.Targets.TargetTrueHeading = new TrueHeading(GeoMath.BearingTo(ctx.Aircraft.Position, target));
        ctx.Targets.PreferredTurnDirection = null;
    }

    /// <summary>
    /// The distance before the crossing fix the positioning point lies, NM: <see cref="CrossingSetUpTurnRadii"/> turn radii at the
    /// ground speed and the type's standard rate, and no less than <see cref="CrossingSetUpMinNm"/>.
    /// </summary>
    internal static double SetUpDistanceNm(PhaseContext ctx) =>
        Math.Max(
            CrossingSetUpMinNm,
            CrossingSetUpTurnRadii * TurnShape.RadiusNm(ctx.Aircraft.GroundSpeed, AircraftPerformance.TurnRate(ctx.AircraftType, ctx.Category))
        );

    /// <summary>
    /// Whether the aircraft crosses a VCOA's crossing fix this tick, judged as the field is (<see cref="CrossesField"/>) with no
    /// runways: the track flown during the tick within 0.5 NM of the fix, the fix ahead, on the published course within 45 degrees.
    /// </summary>
    internal static bool CrossesFix(AircraftState aircraft, ProcedureLeg leg, LatLon fix, double deltaSeconds) =>
        CrossesField(aircraft, leg, fix, null, deltaSeconds);

    internal static void LogLeavingForTheFix(PhaseContext ctx, ProcedureLeg crossing) =>
        Log.DepartureProcedureVCOAAtFtLeavingThe(ctx.Aircraft.Callsign, ctx.Aircraft.Altitude, crossing.FixName);

    internal static void LogCrossedFix(PhaseContext ctx, ProcedureLeg crossing) =>
        Log.DepartureProcedureVCOACrossedAtFt(ctx.Aircraft.Callsign, crossing.FixName, ctx.Aircraft.Altitude);

    internal static void LogClimbStart(PhaseContext ctx, string airport, ProcedureLeg leg, double radiusNm)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            string fit =
                (VcoaOrbitFit.CeilingKias(ctx, leg) is { } kias) ? string.Create(CultureInfo.InvariantCulture, $", fit ceiling {kias} KIAS") : "";
            Log.DepartureProcedureVCOAClimbOverTurnsRadius(ctx.Aircraft.Callsign, airport, leg.Turn, radiusNm, leg.TargetAltitudeFt, fit);
        }
    }

    internal static void LogCrossing(PhaseContext ctx, string airport) =>
        Log.DepartureProcedureVCOAAtFtCrossing(ctx.Aircraft.Callsign, ctx.Aircraft.Altitude, airport);

    /// <summary>
    /// Whether the aircraft is lined up to cross <paramref name="fix"/> on <paramref name="courseTrue"/>: the bearing to the fix within
    /// <see cref="CrossingSetUpToleranceDeg"/> of the course and the heading within 90 degrees of the bearing.
    /// </summary>
    internal static bool LinedUp(AircraftState aircraft, LatLon fix, double courseTrue)
    {
        double bearing = GeoMath.BearingTo(aircraft.Position, fix);
        return (GeoMath.AbsBearingDifference(bearing, courseTrue) <= CrossingSetUpToleranceDeg)
            && (aircraft.TrueHeading.AbsAngleTo(new TrueHeading(bearing)) < 90.0);
    }

    private static double? CrossingTrue(ProcedureLeg leg, AircraftState aircraft) =>
        (leg.CrossingCourseMagnetic is { } crossing) ? new MagneticHeading(crossing).ToTrue(aircraft.Declination).Degrees : null;

    /// <summary>
    /// The turn rate the turn onto the field is made at: the controller's explicit turn rate (TRATE) while one is in force, else the
    /// standard rate capped at the rate of 30 degrees of bank at the present true airspeed.
    /// </summary>
    private static double FieldSteeringRate(PhaseContext ctx, double standard)
    {
        if (ctx.Targets.HasExplicitTurnRate)
        {
            return ctx.Targets.TurnRateOverride ?? standard;
        }

        double tasKts = WindInterpolator.IasToTas(ctx.Aircraft.IndicatedAirspeed, ctx.Aircraft.Altitude);
        return Math.Min(standard, VcoaOrbitFit.MaxTurnRate(tasKts));
    }

    /// <summary>Whether the field lies on the right of the aircraft's track; dead ahead or dead astern takes the orbit's direction.</summary>
    private static bool FieldOnRight(double trackDeg, double bearingToFieldDeg, TurnDirection turn)
    {
        double difference = GeoMath.SignedBearingDifference(trackDeg, bearingToFieldDeg);
        return ((difference == 0.0) || (Math.Abs(difference) == 180.0)) ? (turn == TurnDirection.Right) : (difference > 0.0);
    }

    /// <summary>
    /// Whether <paramref name="arp"/> lies inside the turn circle at the ground-speed radius of <paramref name="rate"/>: the centre
    /// is the radius from the aircraft, square to its track, on the side the field lies on (<paramref name="right"/>), and the field
    /// counts inside within the radius plus <see cref="ExtendMarginNm"/>, or the radius less it while a turn the field steering
    /// commanded on an earlier tick is still in progress (<paramref name="turning"/>).
    /// </summary>
    private static bool FieldInsideTurnCircle(PhaseContext ctx, LatLon arp, double rate, bool right, bool turning)
    {
        double radiusNm = TurnShape.RadiusNm(ctx.Aircraft.GroundSpeed, rate);
        double thresholdNm = turning ? (radiusNm - ExtendMarginNm) : (radiusNm + ExtendMarginNm);
        double centreHeading = Normalize(ctx.Aircraft.TrueTrack.Degrees + (right ? 90.0 : -90.0));
        LatLon centre = GeoMath.ProjectPoint(ctx.Aircraft.Position, new TrueHeading(centreHeading), radiusNm);
        return GeoMath.DistanceNm(centre, arp) < thresholdNm;
    }

    /// <summary>
    /// Distance in NM from <paramref name="point"/> to the track segment <paramref name="start"/> to <paramref name="end"/>: the
    /// cross-track distance when the point lies abeam the segment, else the distance to the nearer end.
    /// </summary>
    private static double DistanceToSegmentNm(LatLon point, LatLon start, LatLon end)
    {
        double lengthNm = GeoMath.DistanceNm(start, end);
        if (lengthNm <= 0.0)
        {
            return GeoMath.DistanceNm(point, start);
        }

        var track = new TrueHeading(GeoMath.BearingTo(start, end));
        double alongNm = GeoMath.AlongTrackDistanceNm(point, start, track);
        if ((alongNm >= 0.0) && (alongNm <= lengthNm))
        {
            return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(point, start, track));
        }

        return Math.Min(GeoMath.DistanceNm(point, start), GeoMath.DistanceNm(point, end));
    }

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

internal static partial class VcoaClimbSteeringLog
{
    [LoggerMessage(Level = LogLevel.Debug, Message = "[DepartureProcedure] {Callsign}: VCOA at {Alt:F0}ft, leaving the orbit for {Fix}")]
    internal static partial void DepartureProcedureVCOAAtFtLeavingThe(this ILogger logger, string callsign, double alt, string? fix);

    [LoggerMessage(Level = LogLevel.Debug, Message = "[DepartureProcedure] {Callsign}: VCOA crossed {Fix} at {Alt:F0}ft")]
    internal static partial void DepartureProcedureVCOACrossedAtFt(this ILogger logger, string callsign, string? fix, double alt);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[DepartureProcedure] {Callsign}: VCOA climb over {Airport}, {Dir} turns, radius {R:F1}nm, to {Alt:F0}ft{Fit}"
    )]
    internal static partial void DepartureProcedureVCOAClimbOverTurnsRadius(
        this ILogger logger,
        string callsign,
        string airport,
        TurnDirection? dir,
        double r,
        double? alt,
        string fit
    );

    [LoggerMessage(Level = LogLevel.Debug, Message = "[DepartureProcedure] {Callsign}: VCOA at {Alt:F0}ft, crossing {Airport}")]
    internal static partial void DepartureProcedureVCOAAtFtCrossing(this ILogger logger, string callsign, double alt, string airport);
}
