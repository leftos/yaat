using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Phases;

/// <summary>
/// Captures approach quality metrics at localizer establishment, the glideslope offset at the final approach fix, and landing.
/// Created in FinalApproachPhase when the aircraft is established on the localizer;
/// stamped with landing time in PhaseRunner when the landing phase completes.
/// </summary>
public sealed class ApproachScore
{
    // Identity
    public required string Callsign { get; init; }
    public required string AircraftType { get; init; }
    public required string ApproachId { get; init; }

    /// <summary>
    /// The runway the approach is flown to; a parallel-runway sidestep before the FAF sample retargets it
    /// (FinalApproachPhase.RetargetRunway).
    /// </summary>
    public required string RunwayId { get; set; }
    public required string AirportCode { get; init; }

    // Intercept metrics
    public double InterceptAngleDeg { get; set; }

    /// <summary>
    /// The intercept angle the pilot's capture rule judged (the runway number counts as well as the final approach course), which
    /// <see cref="IsInterceptAngleLegal"/> is graded on; null when no capture recorded one, and the course angle is graded.
    /// </summary>
    public double? InterceptJudgedAngleDeg { get; set; }
    public double InterceptDistanceNm { get; set; }
    public double MinInterceptDistanceNm { get; set; }
    public double GlideSlopeDeviationFt { get; set; }

    /// <summary>
    /// The glideslope offset (ft, + above) on the first tick the aircraft was inside the final approach fix while established
    /// (on a visual, at the FAF's distance; a runway with no published FAF, five miles). The grade reads it; null when the
    /// approach never reached the FAF, which grades no glideslope term.
    /// </summary>
    public double? GlideSlopeDeviationAtFafFt { get; set; }

    /// <summary>
    /// The glideslope offset (ft, + above) where InterceptCoursePhase captured the localizer of a vectored ILS or GLS; null when
    /// the intercept is not graded (no capture, another approach type, or an exempt final). More than one dot above is graded.
    /// </summary>
    public double? GlideSlopeDeviationAtInterceptFt { get; set; }

    /// <summary>The altitude (ft MSL) at that capture, judged against <see cref="MinGlideSlopeInterceptAltitudeFt"/>; null when not graded.</summary>
    public double? InterceptAltitudeFt { get; set; }

    /// <summary>The chart's minimum glideslope intercept altitude (ft MSL); null when not graded or the data has none.</summary>
    public double? MinGlideSlopeInterceptAltitudeFt { get; set; }
    public double SpeedAtInterceptKts { get; set; }
    public bool WasForced { get; set; }
    public bool IsPatternTraffic { get; set; }

    // TBL 5-9-1 legality
    public double MaxAllowedAngleDeg { get; set; }
    public bool IsInterceptAngleLegal { get; set; }
    public bool IsInterceptDistanceLegal { get; set; }

    // Timestamps (scenario elapsed seconds)
    public double EstablishedAtSeconds { get; set; }
    public double? LandedAtSeconds { get; set; }

    // Position at establishment (for separation computation)
    public double EstablishedLat { get; set; }
    public double EstablishedLon { get; set; }

    public ApproachScoreDto ToSnapshot() =>
        new()
        {
            Callsign = Callsign,
            AircraftType = AircraftType,
            ApproachId = ApproachId,
            RunwayId = RunwayId,
            AirportCode = AirportCode,
            InterceptAngleDeg = InterceptAngleDeg,
            InterceptJudgedAngleDeg = InterceptJudgedAngleDeg,
            InterceptDistanceNm = InterceptDistanceNm,
            MinInterceptDistanceNm = MinInterceptDistanceNm,
            GlideSlopeDeviationFt = GlideSlopeDeviationFt,
            GlideSlopeDeviationAtFafFt = GlideSlopeDeviationAtFafFt,
            GlideSlopeDeviationAtInterceptFt = GlideSlopeDeviationAtInterceptFt,
            InterceptAltitudeFt = InterceptAltitudeFt,
            MinGlideSlopeInterceptAltitudeFt = MinGlideSlopeInterceptAltitudeFt,
            SpeedAtInterceptKts = SpeedAtInterceptKts,
            WasForced = WasForced,
            IsPatternTraffic = IsPatternTraffic,
            MaxAllowedAngleDeg = MaxAllowedAngleDeg,
            IsInterceptAngleLegal = IsInterceptAngleLegal,
            IsInterceptDistanceLegal = IsInterceptDistanceLegal,
            EstablishedAtSeconds = EstablishedAtSeconds,
            LandedAtSeconds = LandedAtSeconds,
            EstablishedLat = EstablishedLat,
            EstablishedLon = EstablishedLon,
        };

    public static ApproachScore FromSnapshot(ApproachScoreDto dto) =>
        new()
        {
            Callsign = dto.Callsign,
            AircraftType = dto.AircraftType,
            ApproachId = dto.ApproachId,
            RunwayId = dto.RunwayId,
            AirportCode = dto.AirportCode,
            InterceptAngleDeg = dto.InterceptAngleDeg,
            InterceptJudgedAngleDeg = dto.InterceptJudgedAngleDeg,
            InterceptDistanceNm = dto.InterceptDistanceNm,
            MinInterceptDistanceNm = dto.MinInterceptDistanceNm,
            GlideSlopeDeviationFt = dto.GlideSlopeDeviationFt,
            GlideSlopeDeviationAtFafFt = dto.GlideSlopeDeviationAtFafFt,
            GlideSlopeDeviationAtInterceptFt = dto.GlideSlopeDeviationAtInterceptFt,
            InterceptAltitudeFt = dto.InterceptAltitudeFt,
            MinGlideSlopeInterceptAltitudeFt = dto.MinGlideSlopeInterceptAltitudeFt,
            SpeedAtInterceptKts = dto.SpeedAtInterceptKts,
            WasForced = dto.WasForced,
            IsPatternTraffic = dto.IsPatternTraffic,
            MaxAllowedAngleDeg = dto.MaxAllowedAngleDeg,
            IsInterceptAngleLegal = dto.IsInterceptAngleLegal,
            IsInterceptDistanceLegal = dto.IsInterceptDistanceLegal,
            EstablishedAtSeconds = dto.EstablishedAtSeconds,
            LandedAtSeconds = dto.LandedAtSeconds,
            EstablishedLat = dto.EstablishedLat,
            EstablishedLon = dto.EstablishedLon,
        };
}
