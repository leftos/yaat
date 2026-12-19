using Yaat.Sim.Phases;

namespace Yaat.Sim.Soak;

/// <summary>How two parallel runways sit relative to each other, measured in the first runway's landing frame.</summary>
/// <param name="CenterlineSeparationNm">The perpendicular distance between the two extended centerlines (NM).</param>
/// <param name="ThresholdOffsetNm">
/// The second runway's threshold along the first runway's landing direction, from the first threshold (NM; positive further
/// down the landing direction).
/// </param>
internal readonly record struct RunwayRelation(double CenterlineSeparationNm, double ThresholdOffsetNm);

/// <summary>
/// A runway's final-approach frame: the landing threshold and the landing direction. A point's distance to the threshold is
/// positive on final and negative past the threshold; its cross-track distance is positive right of the landing direction.
/// </summary>
/// <param name="Threshold">The landing threshold.</param>
/// <param name="LandingHeading">The landing direction (true).</param>
/// <param name="AirportId">The airport's ICAO id (<see cref="MetarParser.ToIcao"/>: "SFO" is "KSFO").</param>
/// <param name="Designator">The landing-end designator.</param>
internal readonly record struct FinalCourseFrame(LatLon Threshold, TrueHeading LandingHeading, string AirportId, string Designator)
{
    /// <summary>Gets the "AIRPORT RUNWAY" key the report groups by.</summary>
    public string RunwayKey => $"{AirportId} {Designator}";

    /// <summary>Builds the frame of the end <paramref name="runway"/> lands on.</summary>
    /// <param name="runway">The runway, its approach end selected.</param>
    /// <returns>The frame at that end's threshold.</returns>
    public static FinalCourseFrame From(RunwayInfo runway) =>
        new(
            new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude),
            runway.TrueHeading,
            MetarParser.ToIcao(runway.AirportId),
            runway.Designator
        );

    /// <summary>The distance from <paramref name="point"/> to the threshold along the final course.</summary>
    /// <param name="point">The position measured.</param>
    /// <returns>NM, positive on final and negative past the threshold.</returns>
    public double DistanceToThresholdNm(LatLon point) => -GeoMath.AlongTrackDistanceNm(point, Threshold, LandingHeading);

    /// <summary>The signed distance from <paramref name="point"/> to the extended centerline.</summary>
    /// <param name="point">The position measured.</param>
    /// <returns>NM, positive right of the landing direction.</returns>
    public double CrossTrackNm(LatLon point) => GeoMath.SignedCrossTrackDistanceNm(point, Threshold, LandingHeading);

    /// <summary>How <paramref name="b"/> sits in <paramref name="a"/>'s frame, when the two are parallel runways.</summary>
    /// <param name="a">The runway whose frame measures the relation.</param>
    /// <param name="b">The other runway.</param>
    /// <returns>The relation, or null when the runways are not parallel (<see cref="RunwayGeometry.AreParallelRunways"/>).</returns>
    public static RunwayRelation? Relate(RunwayInfo a, RunwayInfo b)
    {
        if (!RunwayGeometry.AreParallelRunways(a, b))
        {
            return null;
        }

        var bThreshold = new LatLon(b.ThresholdLatitude, b.ThresholdLongitude);
        double offset = GeoMath.AlongTrackDistanceNm(bThreshold, new LatLon(a.ThresholdLatitude, a.ThresholdLongitude), a.TrueHeading);
        return new RunwayRelation(RunwayGeometry.CenterlineSeparationNm(a, b), offset);
    }
}
