namespace Yaat.Sim.Soak;

/// <summary>
/// The arrival-spacing report of one run: every arrival seen on final, each pair's closest spacing, the overtakes between
/// them and the landing order per runway. Distances are nautical miles and times are scenario elapsed seconds.
/// </summary>
public sealed record ArrivalSpacingReport
{
    /// <summary>Gets the in-trail spacing (NM) below which a pair is flagged.</summary>
    public required double ThresholdNm { get; init; }

    /// <summary>Gets the farthest distance from the threshold (NM) at which an aircraft counts as on final.</summary>
    public required double MaxFinalNm { get; init; }

    /// <summary>Gets the sampling interval in sim seconds.</summary>
    public int SampleIntervalSeconds { get; init; } = 1;

    /// <summary>Gets the parallel-runway relations seen, one per pair of runways.</summary>
    public required IReadOnlyList<RunwayRelationRecord> RunwayRelations { get; init; }

    /// <summary>Gets the arrivals, ordered by the time each was first on final, then by key.</summary>
    public required IReadOnlyList<ArrivalRecord> Arrivals { get; init; }

    /// <summary>Gets the arrival keys that touched down, per "AIRPORT RUNWAY", in touchdown order.</summary>
    public required IReadOnlyDictionary<string, IReadOnlyList<string>> LandingOrder { get; init; }

    /// <summary>Gets the pairs, flagged first, then by closest longitudinal spacing.</summary>
    public required IReadOnlyList<PairRecord> Pairs { get; init; }

    /// <summary>Gets every overtake, in time order.</summary>
    public required IReadOnlyList<OvertakeEvent> Overtakes { get; init; }
}

/// <summary>How two parallel runways sit, measured in the frame of <see cref="RunwayA"/>.</summary>
public sealed record RunwayRelationRecord
{
    /// <summary>Gets the first runway ("AIRPORT RUNWAY"), whose frame measures the relation.</summary>
    public required string RunwayA { get; init; }

    /// <summary>Gets the second runway ("AIRPORT RUNWAY").</summary>
    public required string RunwayB { get; init; }

    /// <summary>Gets the perpendicular distance between the two centerlines (NM).</summary>
    public required double CenterlineSeparationNm { get; init; }

    /// <summary>Gets the along-track position of the second threshold in the first runway's landing direction (NM).</summary>
    public required double ThresholdOffsetNm { get; init; }
}

/// <summary>One arrival: its type, how it spawned, when it reached final and when it touched down.</summary>
public sealed record ArrivalRecord
{
    /// <summary>Gets the arrival key: the callsign, with "#2", "#3"... for a later visit to final.</summary>
    public required string Callsign { get; init; }

    /// <summary>Gets the aircraft type designator.</summary>
    public required string Type { get; init; }

    /// <summary>Gets the CWT category, or null when the type has none.</summary>
    public required string? Cwt { get; init; }

    /// <summary>Gets the coarse wake class.</summary>
    public required string WakeClass { get; init; }

    /// <summary>Gets a value indicating whether the type is a heavy, a super or a B757.</summary>
    public required bool HeavyOrB757 { get; init; }

    /// <summary>Gets the airport of the runway last flown on final.</summary>
    public required string Airport { get; init; }

    /// <summary>Gets the runway last flown on final.</summary>
    public required string Runway { get; init; }

    /// <summary>Gets how the aircraft entered the scenario (see <see cref="ArrivalSpawnCatalog"/>).</summary>
    public required string SpawnKind { get; init; }

    /// <summary>Gets the authored spawn delay in seconds, or null when the scenario does not list the aircraft.</summary>
    public required int? SpawnDelaySeconds { get; init; }

    /// <summary>Gets the first sample time on final.</summary>
    public required double FirstOnFinalSeconds { get; init; }

    /// <summary>Gets the distance to the threshold at the first sample on final (NM).</summary>
    public required double FirstOnFinalDistanceNm { get; init; }

    /// <summary>Gets the touchdown time, or null when the arrival did not touch down.</summary>
    public required double? TouchdownSeconds { get; init; }

    /// <summary>Gets the number of go-arounds flown from final.</summary>
    public required int GoArounds { get; init; }
}

/// <summary>One aircraft's position at a pair's closest longitudinal spacing.</summary>
public sealed record PositionAtMin
{
    /// <summary>Gets the latitude.</summary>
    public required double Lat { get; init; }

    /// <summary>Gets the longitude.</summary>
    public required double Lon { get; init; }

    /// <summary>Gets the altitude (ft MSL).</summary>
    public required double AltFt { get; init; }

    /// <summary>Gets the distance to its own threshold (NM).</summary>
    public required double DistToThresholdNm { get; init; }

    /// <summary>Gets the cross-track distance from its own centerline (NM, positive right).</summary>
    public required double CrossTrackNm { get; init; }
}

/// <summary>The two aircraft's positions at a pair's closest longitudinal spacing.</summary>
public sealed record PairPositions
{
    /// <summary>Gets the position of aircraft A.</summary>
    public required PositionAtMin A { get; init; }

    /// <summary>Gets the position of aircraft B.</summary>
    public required PositionAtMin B { get; init; }
}

/// <summary>
/// One pair of arrivals on final together: in trail to one runway, or on parallel runways. The stagger is the geometric
/// along-track difference with both projected into A's runway frame (position on the scope); the landing-order measure beside
/// it is the difference of the two distances to their own thresholds. For an in-trail pair the two are the same.
/// </summary>
public sealed record PairRecord
{
    /// <summary>The kind of two arrivals to the same runway.</summary>
    public const string InTrailKind = "in-trail";

    /// <summary>The kind of two arrivals to parallel runways.</summary>
    public const string ParallelKind = "parallel";

    /// <summary>Gets the pair kind, "in-trail" or "parallel".</summary>
    public required string Kind { get; init; }

    /// <summary>Gets the ordinal-first arrival key.</summary>
    public required string A { get; init; }

    /// <summary>Gets the ordinal-second arrival key.</summary>
    public required string B { get; init; }

    /// <summary>Gets the runway of A ("AIRPORT RUNWAY").</summary>
    public required string RunwayA { get; init; }

    /// <summary>Gets the runway of B ("AIRPORT RUNWAY").</summary>
    public required string RunwayB { get; init; }

    /// <summary>Gets the aircraft that lands first: the touchdown order when both landed, else the order at the last co-sample.</summary>
    public required string Leader { get; init; }

    /// <summary>Gets the other aircraft.</summary>
    public required string Follower { get; init; }

    /// <summary>Gets the aircraft closer to its threshold at the closest stagger.</summary>
    public required string LeaderAtMin { get; init; }

    /// <summary>
    /// Gets the on-approach wake separation for the order at the closest stagger (NM; 0 for none or a parallel pair).
    /// </summary>
    public required double WakeRequiredNm { get; init; }

    /// <summary>Gets the closest geometric stagger (NM).</summary>
    public required double MinLongitudinalNm { get; init; }

    /// <summary>Gets the time of the closest longitudinal spacing.</summary>
    public required double AtSeconds { get; init; }

    /// <summary>Gets the lateral spacing at that time (NM, both in A's frame).</summary>
    public required double LateralAtMinNm { get; init; }

    /// <summary>Gets the landing-order difference at that time (NM, each to its own threshold).</summary>
    public required double LandingOrderAtMinNm { get; init; }

    /// <summary>Gets both positions at that time.</summary>
    public required PairPositions PositionsAtMin { get; init; }

    /// <summary>Gets the closest landing-order difference (NM, each to its own threshold).</summary>
    public required double MinLandingOrderNm { get; init; }

    /// <summary>Gets the time of the closest landing-order difference.</summary>
    public required double MinLandingOrderAtSeconds { get; init; }

    /// <summary>Gets the closest lateral spacing (NM, both in A's frame).</summary>
    public required double MinLateralNm { get; init; }

    /// <summary>Gets the time of the closest lateral spacing.</summary>
    public required double MinLateralAtSeconds { get; init; }

    /// <summary>Gets the number of seconds both were on final together.</summary>
    public required int CoSampledSeconds { get; init; }

    /// <summary>Gets a value indicating whether the pair is flagged.</summary>
    public required bool Flagged { get; init; }

    /// <summary>Gets the reasons the pair is flagged.</summary>
    public required IReadOnlyList<string> FlagReasons { get; init; }
}

/// <summary>One aircraft passing another on final: the order to the thresholds flipped.</summary>
public sealed record OvertakeEvent
{
    /// <summary>Gets the sample time of the flip.</summary>
    public required double AtSeconds { get; init; }

    /// <summary>Gets the arrival that moved ahead.</summary>
    public required string Overtaker { get; init; }

    /// <summary>Gets the arrival that was passed.</summary>
    public required string Overtaken { get; init; }

    /// <summary>Gets the overtaker's runway.</summary>
    public required string OvertakerRunway { get; init; }

    /// <summary>Gets the overtaken aircraft's runway.</summary>
    public required string OvertakenRunway { get; init; }

    /// <summary>Gets the overtaker's type designator.</summary>
    public required string OvertakerType { get; init; }

    /// <summary>Gets a value indicating whether the overtaker is a heavy, a super or a B757.</summary>
    public required bool OvertakerHeavyOrB757 { get; init; }

    /// <summary>Gets the overtaker's distance to its threshold at the flip (NM).</summary>
    public required double OvertakerDistToThresholdNm { get; init; }

    /// <summary>Gets a value indicating whether both fly to one runway (a landing-order swap).</summary>
    public required bool SameRunway { get; init; }
}
