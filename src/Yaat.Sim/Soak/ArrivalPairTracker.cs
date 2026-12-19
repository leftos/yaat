namespace Yaat.Sim.Soak;

/// <summary>One aircraft on final at one sample, measured in its own runway's frame.</summary>
internal readonly record struct OnFinalSample
{
    /// <summary>Gets the arrival key (the callsign, with "#n" for a later visit to final).</summary>
    public required string Key { get; init; }

    /// <summary>Gets the aircraft type designator.</summary>
    public required string AircraftType { get; init; }

    /// <summary>Gets the frame of the runway the aircraft flies to.</summary>
    public required FinalCourseFrame Frame { get; init; }

    /// <summary>Gets the position.</summary>
    public required LatLon Position { get; init; }

    /// <summary>Gets the altitude (ft MSL).</summary>
    public required double AltitudeFt { get; init; }

    /// <summary>Gets the distance to its own threshold (NM).</summary>
    public required double DistanceNm { get; init; }

    /// <summary>Gets the cross-track distance from its own centerline (NM, positive right).</summary>
    public required double CrossTrackNm { get; init; }
}

/// <summary>Two arrivals on final at the same sample; <see cref="A"/> is the ordinal-first key.</summary>
/// <param name="ElapsedSeconds">The sample time.</param>
/// <param name="A">The ordinal-first arrival.</param>
/// <param name="B">The ordinal-second arrival.</param>
internal readonly record struct PairSample(double ElapsedSeconds, OnFinalSample A, OnFinalSample B);

/// <summary>
/// The running minima and order of one pair of arrivals. The stagger is the geometric along-track difference, both aircraft
/// projected into A's runway frame (position on the scope); its minimum and its sign drive the report, and a flip of the sign
/// is an overtake. The sign has a dead band: it is set only when the two are at least <see cref="SignDeadBandNm"/> apart, so a
/// pair that starts abeam has no order yet and its first separation is not an overtake. Beside it, the landing-order measure
/// is the difference of the distances to each aircraft's own threshold. For an in-trail pair the two measures are the same.
/// An in-trail pair's wake requirement follows the order at each sample: smaller distance to the threshold leads.
/// </summary>
/// <param name="kind">The pair kind, <see cref="PairRecord.InTrailKind"/> or <see cref="PairRecord.ParallelKind"/>.</param>
/// <param name="a">The ordinal-first arrival key.</param>
/// <param name="b">The ordinal-second arrival key.</param>
internal sealed class ArrivalPairTracker(string kind, string a, string b)
{
    /// <summary>The smallest geometric difference (NM) that sets or flips the pair's order.</summary>
    public const double SignDeadBandNm = 0.05;

    private readonly List<OvertakeEvent> _overtakes = [];
    private PairSample _atMin;
    private PairSample _last;
    private double _minLongitudinalNm = double.MaxValue;
    private double _lateralAtMinNm;
    private double _landingOrderAtMinNm;
    private double _wakeAtMinNm;
    private double _minLandingOrderNm = double.MaxValue;
    private double _minLandingOrderAtSeconds;
    private double _minLateralNm = double.MaxValue;
    private double _minLateralAtSeconds;
    private int _coSampledSeconds;
    private int _sign;
    private bool _belowWake;

    /// <summary>Gets the pair kind.</summary>
    public string Kind { get; } = kind;

    /// <summary>Gets the ordinal-first arrival key.</summary>
    public string A { get; } = a;

    /// <summary>Gets the ordinal-second arrival key.</summary>
    public string B { get; } = b;

    /// <summary>Takes one co-sample of the pair.</summary>
    /// <param name="sample">Both aircraft at one sample time.</param>
    /// <returns>The overtake this sample completes, or null.</returns>
    public OvertakeEvent? Observe(PairSample sample)
    {
        _coSampledSeconds++;
        _last = sample;
        double geometric = sample.A.DistanceNm - sample.A.Frame.DistanceToThresholdNm(sample.B.Position);
        double landingOrder = Math.Abs(sample.A.DistanceNm - sample.B.DistanceNm);
        double lateral = Math.Abs(sample.A.Frame.CrossTrackNm(sample.B.Position) - sample.A.CrossTrackNm);
        double wake = WakeFor(sample);
        _belowWake |= Math.Abs(geometric) < wake;
        if (Math.Abs(geometric) < _minLongitudinalNm)
        {
            _minLongitudinalNm = Math.Abs(geometric);
            _atMin = sample;
            _lateralAtMinNm = lateral;
            _landingOrderAtMinNm = landingOrder;
            _wakeAtMinNm = wake;
        }

        if (landingOrder < _minLandingOrderNm)
        {
            _minLandingOrderNm = landingOrder;
            _minLandingOrderAtSeconds = sample.ElapsedSeconds;
        }

        if (lateral < _minLateralNm)
        {
            _minLateralNm = lateral;
            _minLateralAtSeconds = sample.ElapsedSeconds;
        }

        return ObserveOrder(sample, geometric);
    }

    /// <summary>The pair's record, flagged against <paramref name="thresholdNm"/>.</summary>
    /// <param name="thresholdNm">The in-trail spacing below which an in-trail pair is flagged.</param>
    /// <param name="touchdownOf">The touchdown time of an arrival key, or null when it did not touch down.</param>
    /// <returns>The record; leader and follower are the touchdown order when both landed, else the order at the last co-sample.</returns>
    /// <exception cref="InvalidOperationException">The pair was never sampled.</exception>
    public PairRecord ToRecord(double thresholdNm, Func<string, double?> touchdownOf)
    {
        if (_coSampledSeconds == 0)
        {
            throw new InvalidOperationException($"Pair {A}/{B} has no sample");
        }

        (string leader, string follower) = LandingOrder(touchdownOf);
        List<string> reasons = FlagReasons(thresholdNm);
        return new PairRecord
        {
            Kind = Kind,
            A = A,
            B = B,
            RunwayA = _atMin.A.Frame.RunwayKey,
            RunwayB = _atMin.B.Frame.RunwayKey,
            Leader = leader,
            Follower = follower,
            LeaderAtMin = OrderOf(_atMin).Leader.Key,
            WakeRequiredNm = _wakeAtMinNm,
            MinLongitudinalNm = _minLongitudinalNm,
            AtSeconds = _atMin.ElapsedSeconds,
            LateralAtMinNm = _lateralAtMinNm,
            LandingOrderAtMinNm = _landingOrderAtMinNm,
            PositionsAtMin = new PairPositions { A = PositionOf(_atMin.A), B = PositionOf(_atMin.B) },
            MinLandingOrderNm = _minLandingOrderNm,
            MinLandingOrderAtSeconds = _minLandingOrderAtSeconds,
            MinLateralNm = _minLateralNm,
            MinLateralAtSeconds = _minLateralAtSeconds,
            CoSampledSeconds = _coSampledSeconds,
            Flagged = reasons.Count > 0,
            FlagReasons = reasons,
        };
    }

    private static (OnFinalSample Leader, OnFinalSample Follower) OrderOf(PairSample sample) =>
        sample.A.DistanceNm <= sample.B.DistanceNm ? (sample.A, sample.B) : (sample.B, sample.A);

    private double WakeFor(PairSample sample)
    {
        if (Kind != PairRecord.InTrailKind)
        {
            return 0;
        }

        (OnFinalSample leader, OnFinalSample follower) = OrderOf(sample);
        return ArrivalClassification.WakeRequiredNm(leader.AircraftType, follower.AircraftType);
    }

    private (string Leader, string Follower) LandingOrder(Func<string, double?> touchdownOf)
    {
        if ((touchdownOf(A) is { } aDown) && (touchdownOf(B) is { } bDown))
        {
            return aDown <= bDown ? (A, B) : (B, A);
        }

        (OnFinalSample leader, OnFinalSample follower) = OrderOf(_last);
        return (leader.Key, follower.Key);
    }

    private OvertakeEvent? ObserveOrder(PairSample sample, double geometric)
    {
        if (Math.Abs(geometric) < SignDeadBandNm)
        {
            return null;
        }

        int previous = _sign;
        _sign = Math.Sign(geometric);
        if ((previous == 0) || (previous == _sign))
        {
            return null;
        }

        // A was farther out (positive) and is now ahead: A overtook B; the other way round, B overtook A.
        (OnFinalSample overtaker, OnFinalSample overtaken) = previous > 0 ? (sample.A, sample.B) : (sample.B, sample.A);
        var overtake = new OvertakeEvent
        {
            AtSeconds = sample.ElapsedSeconds,
            Overtaker = overtaker.Key,
            Overtaken = overtaken.Key,
            OvertakerRunway = overtaker.Frame.RunwayKey,
            OvertakenRunway = overtaken.Frame.RunwayKey,
            OvertakerType = overtaker.AircraftType,
            OvertakerHeavyOrB757 = ArrivalClassification.IsHeavyOrB757(overtaker.AircraftType),
            OvertakerDistToThresholdNm = overtaker.DistanceNm,
            SameRunway = Kind == PairRecord.InTrailKind,
        };
        _overtakes.Add(overtake);
        return overtake;
    }

    private List<string> FlagReasons(double thresholdNm)
    {
        var reasons = new List<string>();
        if (Kind == PairRecord.InTrailKind)
        {
            AddIf(reasons, _minLongitudinalNm < thresholdNm, "below-threshold");
            AddIf(reasons, _belowWake, "below-wake");
            AddIf(reasons, _overtakes.Count > 0, "same-runway-overtake");
            return reasons;
        }

        AddIf(reasons, _overtakes.Count > 0, "overtake");
        AddIf(reasons, _overtakes.Any(o => o.OvertakerHeavyOrB757), "heavy-or-b757-overtook");
        return reasons;
    }

    private static void AddIf(List<string> reasons, bool condition, string reason)
    {
        if (condition)
        {
            reasons.Add(reason);
        }
    }

    private static PositionAtMin PositionOf(OnFinalSample sample) =>
        new()
        {
            Lat = sample.Position.Lat,
            Lon = sample.Position.Lon,
            AltFt = sample.AltitudeFt,
            DistToThresholdNm = sample.DistanceNm,
            CrossTrackNm = sample.CrossTrackNm,
        };
}
