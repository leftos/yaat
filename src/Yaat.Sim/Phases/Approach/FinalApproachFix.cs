using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Phases.Approach;

/// <summary>
/// Whether an aircraft on an instrument approach to a runway is inside the final approach fix. The banded tests
/// (<see cref="IsInside"/>, <see cref="IsInsidePublishedFaf"/>, <see cref="IsInsidePublishedFafOnCourse"/>) require it established
/// on the final — out on the approach side of the threshold (<see cref="AirborneFollowHelper.AlongFinalNm"/> at or beyond zero)
/// and within <see cref="AirborneFollowHelper.OnFinalMaxCrossTrackNm"/> of the course — and no further out than a limit measured
/// to the landing threshold (the pavement threshold plus the published displacement, the datum the approach is flown on); off
/// the final (abeam, out on a feeder, past the threshold) is outside them (7110.65 §5-7-1.b.4: inside the final approach fix
/// <em>on final</em>). <see cref="IsWithinFafDistanceOnCourse"/> is distance only, with no band. The tests differ in the limit
/// and the course they measure from:
/// <list type="bullet">
/// <item><see cref="IsInside"/> limits to <see cref="ApproachGateDatabase.InsideFafLimitNm"/>, the published FAF capped at
/// five miles: the speed rule's test (7110.65 §5-7-1.b.4) and the cross-runway FOLLOW refusal's.</item>
/// <item><see cref="IsInsidePublishedFaf"/> limits to the published FAF distance uncapped (five miles when the runway has no
/// published FAF): the test the approach altitude hold reads.</item>
/// <item><see cref="IsWithinFafDistanceOnCourse"/> measures along the cleared final approach course from the landing threshold
/// against the cleared procedure's own FAF (the runway table's, then five miles, when it has none), however far off the
/// course: the test the outside-FAF go-around fill reads.</item>
/// <item><see cref="IsInsidePublishedFafOnCourse"/> measures the cross-track from the cleared final approach course and the
/// distance as the straight line to the landing threshold, against the same uncapped FAF distance: the approach grade's FAF
/// glideslope sampler.</item>
/// </list>
/// <paramref name="layout"/> carries the runway end's published threshold displacement; pass null when no airport map is
/// available, which reads the runway as undisplaced.
/// </summary>
public static class FinalApproachFix
{
    public static bool IsInside(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout? layout) =>
        IsInsideWithin(aircraft, runway, layout, ApproachGateDatabase.InsideFafLimitNm);

    /// <summary>
    /// <see cref="IsInside"/> against the published FAF distance with no five-mile cap; a runway with no published FAF is
    /// limited to <see cref="ApproachGateDatabase.InsideFafCeilingNm"/>.
    /// </summary>
    public static bool IsInsidePublishedFaf(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout? layout) =>
        IsInsideWithin(aircraft, runway, layout, fafNm => fafNm ?? ApproachGateDatabase.InsideFafCeilingNm);

    /// <summary>
    /// Whether the aircraft is no further out along <paramref name="clearance"/>'s final approach course, measured from the
    /// landing threshold (<see cref="LandingThreshold.Resolve(RunwayInfo, AirportGroundLayout?)"/>), than the cleared
    /// procedure's own final approach fix — the runway table's FAF distance when the procedure has none, then
    /// <see cref="ApproachGateDatabase.InsideFafCeilingNm"/> — however far off the course, and anywhere short of or past the
    /// threshold. An offset final (an LDA course) is so measured along its own course, not the runway centerline.
    /// </summary>
    public static bool IsWithinFafDistanceOnCourse(
        AircraftState aircraft,
        RunwayInfo runway,
        AirportGroundLayout? layout,
        ApproachClearance clearance
    )
    {
        LatLon landing = LandingThreshold.Resolve(runway, layout);
        double outNm = -GeoMath.AlongTrackDistanceNm(aircraft.Position, landing, clearance.FinalApproachCourse);
        return outNm <= FafDistanceOnCourseNm(runway, layout, clearance, landing);
    }

    /// <summary>
    /// The cleared procedure's FAF distance out along its final approach course from <paramref name="landing"/>; with no
    /// procedure FAF, the runway table's FAF distance to the landing threshold, then <see cref="ApproachGateDatabase.InsideFafCeilingNm"/>.
    /// </summary>
    private static double FafDistanceOnCourseNm(RunwayInfo runway, AirportGroundLayout? layout, ApproachClearance clearance, LatLon landing)
    {
        CifpApproachProcedure? procedure =
            clearance.Procedure ?? NavigationDatabase.Instance.GetApproach(clearance.AirportCode, clearance.ApproachId);
        double? procedureFafNm =
            ((procedure is not null) && (ApproachFinalCrossings.FafPosition(procedure) is { } faf))
                ? -GeoMath.AlongTrackDistanceNm(faf, landing, clearance.FinalApproachCourse)
                : null;
        // A FAF that resolves at or behind the landing threshold on the course is not where the procedure codes it (a fix
        // name resolved elsewhere): the runway's own figure stands in.
        if (procedureFafNm is > 0.0)
        {
            return procedureFafNm.Value;
        }

        return PublishedFafNm(runway, DisplacementNm(runway, layout)) ?? ApproachGateDatabase.InsideFafCeilingNm;
    }

    /// <summary>
    /// The approach grade's FAF sampler test: out on the approach side of the threshold, within
    /// <see cref="AirborneFollowHelper.OnFinalMaxCrossTrackNm"/> of the cleared final approach course (through
    /// <paramref name="courseAnchor"/> on <paramref name="finalApproachCourse"/>) rather than the runway centerline, and no further
    /// from the landing threshold, in a straight line, than the runway table's FAF distance (the datum the table is built on;
    /// five miles when the runway has none). An approach whose final course is offset from the runway (an LDA-coded course) is
    /// so sampled where it crosses the table FAF's distance on its own course; on a straight-in it is
    /// <see cref="IsInsidePublishedFaf"/>.
    /// </summary>
    public static bool IsInsidePublishedFafOnCourse(
        AircraftState aircraft,
        RunwayInfo runway,
        AirportGroundLayout? layout,
        LatLon courseAnchor,
        TrueHeading finalApproachCourse
    )
    {
        if (AirborneFollowHelper.AlongFinalNm(aircraft.Position, runway) < 0.0)
        {
            return false;
        }

        double displacementNm = DisplacementNm(runway, layout);
        double limitNm = PublishedFafNm(runway, displacementNm) ?? ApproachGateDatabase.InsideFafCeilingNm;
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        if (GeoMath.DistanceNm(aircraft.Position, threshold) + displacementNm > limitNm)
        {
            return false;
        }

        return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, courseAnchor, finalApproachCourse))
            <= AirborneFollowHelper.OnFinalMaxCrossTrackNm;
    }

    /// <summary>
    /// The 7110.65 §5-7-1.b.4 speed-adjustment limit (nm from the landing threshold): "inside the final approach fix on final or a
    /// point 5 miles from the runway, whichever is closer to the runway" — the published FAF distance capped at
    /// <see cref="ApproachGateDatabase.InsideFafCeilingNm"/> (<see cref="ApproachGateDatabase.InsideFafLimitNm"/>), the ceiling when
    /// the runway has no published FAF. Every site that refuses, releases or forbids restoring a controller speed on final reads it.
    /// </summary>
    public static double SpeedAdjustLimitNm(RunwayInfo runway, AirportGroundLayout? layout) =>
        ApproachGateDatabase.InsideFafLimitNm(PublishedFafNm(runway, DisplacementNm(runway, layout)));

    /// <summary>
    /// The words naming a <see cref="SpeedAdjustLimitNm"/> in a refusal: "the final approach fix" when the FAF is the closer point,
    /// "5nm final" when five miles is.
    /// </summary>
    public static string SpeedAdjustLimitWords(double limitNm) => SpeedAdjustLimitIsFaf(limitNm) ? "the final approach fix" : "5nm final";

    /// <summary>
    /// Whether a <see cref="SpeedAdjustLimitNm"/> is the final approach fix (a published FAF closer than five miles) rather than
    /// the five-mile point.
    /// </summary>
    public static bool SpeedAdjustLimitIsFaf(double limitNm) => limitNm < ApproachGateDatabase.InsideFafCeilingNm;

    private static bool IsInsideWithin(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout? layout, Func<double?, double> limitNm) =>
        IsWithinFafDistance(aircraft, runway, layout, limitNm) && (CrossTrackNm(aircraft, runway) <= AirborneFollowHelper.OnFinalMaxCrossTrackNm);

    /// <summary>
    /// Whether the aircraft is out on the approach side of the threshold and no further out than <paramref name="limitNm"/> (given
    /// the published FAF distance) from the landing threshold, both measured along the runway's extended centerline.
    /// </summary>
    private static bool IsWithinFafDistance(AircraftState aircraft, RunwayInfo runway, AirportGroundLayout? layout, Func<double?, double> limitNm)
    {
        double displacementNm = DisplacementNm(runway, layout);
        double alongNm = AirborneFollowHelper.AlongFinalNm(aircraft.Position, runway);
        double? fafNm = PublishedFafNm(runway, displacementNm);
        return (alongNm >= 0.0) && (alongNm + displacementNm <= limitNm(fafNm));
    }

    /// <summary>The runway end's published threshold displacement (nm); zero with no layout.</summary>
    internal static double DisplacementNm(RunwayInfo runway, AirportGroundLayout? layout) =>
        LandingThreshold.DisplacementFt(runway, layout) / GeoMath.FeetPerNm;

    /// <summary>The published FAF distance (nm) to the landing threshold <paramref name="displacementNm"/> downfield; null with none.</summary>
    private static double? PublishedFafNm(RunwayInfo runway, double displacementNm) =>
        ApproachGateDatabase.GetFafDistanceNm(runway.AirportId, runway.Designator, displacementNm);

    /// <summary>The aircraft's absolute distance from the runway's extended centerline, the cross-track <see cref="IsInside"/> tests.</summary>
    public static double CrossTrackNm(AircraftState aircraft, RunwayInfo runway)
    {
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(aircraft.Position, threshold, runway.TrueHeading));
    }
}
