using System.Diagnostics.CodeAnalysis;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Soak;

/// <summary>The arrival-spacing sampler's settings.</summary>
/// <param name="ThresholdNm">The in-trail spacing (NM) below which an in-trail pair is flagged.</param>
/// <param name="MaxFinalNm">The farthest distance from the threshold (NM) at which an aircraft counts as on final.</param>
public sealed record ArrivalSpacingOptions(double ThresholdNm, double MaxFinalNm);

/// <summary>
/// Measures arrival spacing from world snapshots taken every sim second. An aircraft is on final while it flies
/// <see cref="FinalApproachPhase"/> (or <see cref="LandingPhase"/> before touchdown), airborne, with an assigned runway, between
/// the threshold and <see cref="ArrivalSpacingOptions.MaxFinalNm"/>; each is measured in its own runway's frame. Every two
/// arrivals on final together to one runway are an in-trail pair, and to parallel runways a parallel pair. An aircraft that
/// leaves final and comes back, or changes runway on final, is a new arrival keyed "CALLSIGN#2". The output depends only on
/// the samples: snapshots are read in ordinal callsign order and pairs are kept by ordinal key.
/// </summary>
/// <param name="catalog">The scenario's authored aircraft, for the spawn labels.</param>
/// <param name="options">The sampler's settings.</param>
public sealed class ArrivalSpacingSampler(ArrivalSpawnCatalog catalog, ArrivalSpacingOptions options)
{
    private readonly SortedDictionary<string, ArrivalTrack> _arrivals = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _latestKey = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _visits = new(StringComparer.Ordinal);
    private readonly HashSet<string> _onFinalSinceGoAround = new(StringComparer.Ordinal);
    private HashSet<string> _onFinalLastSample = new(StringComparer.Ordinal);
    private readonly SortedDictionary<(string A, string B), ArrivalPairTracker> _pairs = new(OrdinalPairComparer.Instance);
    private readonly Dictionary<(string A, string B), RunwayRelation?> _relations = [];
    private readonly SortedDictionary<(string A, string B), RunwayRelationRecord> _relationRecords = new(OrdinalPairComparer.Instance);
    private readonly List<OvertakeEvent> _overtakes = [];

    /// <summary>Takes one sample of the world.</summary>
    /// <param name="aircraft">The world snapshot.</param>
    /// <param name="elapsedSeconds">The scenario's elapsed seconds at the snapshot.</param>
    public void Sample(IReadOnlyList<AircraftState> aircraft, double elapsedSeconds)
    {
        var onFinal = new List<(OnFinalSample Sample, RunwayInfo Runway)>();
        var nowOnFinal = new HashSet<string>(StringComparer.Ordinal);
        foreach (AircraftState a in aircraft.OrderBy(x => x.Callsign, StringComparer.Ordinal))
        {
            ObserveLifecycle(a, elapsedSeconds);
            if (!TryOnFinal(a, out RunwayInfo? runway, out FinalCourseFrame frame, out double distanceNm))
            {
                continue;
            }

            string key = EnsureTrack(a, frame, distanceNm, elapsedSeconds);
            nowOnFinal.Add(a.Callsign);
            OnFinalSample sample = new()
            {
                Key = key,
                AircraftType = a.AircraftType,
                Frame = frame,
                Position = a.Position,
                AltitudeFt = a.Altitude,
                DistanceNm = distanceNm,
                CrossTrackNm = frame.CrossTrackNm(a.Position),
            };
            onFinal.Add((sample, runway));
        }

        _onFinalLastSample = nowOnFinal;
        ObservePairs(onFinal, elapsedSeconds);
    }

    /// <summary>The report of everything sampled so far.</summary>
    /// <returns>The report, in the documented deterministic order.</returns>
    public ArrivalSpacingReport Build()
    {
        List<ArrivalRecord> arrivals =
        [
            .. _arrivals.Values.OrderBy(t => t.FirstOnFinalSeconds).ThenBy(t => t.Key, StringComparer.Ordinal).Select(t => t.ToRecord()),
        ];
        List<PairRecord> pairs =
        [
            .. _pairs
                .Values.Select(p => p.ToRecord(options.ThresholdNm, TouchdownOf))
                .OrderByDescending(p => p.Flagged)
                .ThenBy(p => p.MinLongitudinalNm)
                .ThenBy(p => p.A, StringComparer.Ordinal)
                .ThenBy(p => p.B, StringComparer.Ordinal),
        ];
        List<OvertakeEvent> overtakes =
        [
            .. _overtakes.OrderBy(o => o.AtSeconds).ThenBy(o => o.Overtaker, StringComparer.Ordinal).ThenBy(o => o.Overtaken, StringComparer.Ordinal),
        ];
        return new ArrivalSpacingReport
        {
            ThresholdNm = options.ThresholdNm,
            MaxFinalNm = options.MaxFinalNm,
            RunwayRelations = [.. _relationRecords.Values],
            Arrivals = arrivals,
            LandingOrder = BuildLandingOrder(),
            Pairs = pairs,
            Overtakes = overtakes,
        };
    }

    private double? TouchdownOf(string key) => _arrivals.TryGetValue(key, out ArrivalTrack? track) ? track.TouchdownSeconds : null;

    private SortedDictionary<string, IReadOnlyList<string>> BuildLandingOrder()
    {
        var order = new SortedDictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        IEnumerable<IGrouping<string, ArrivalTrack>> byRunway = _arrivals
            .Values.Where(t => t.TouchdownSeconds is not null)
            .GroupBy(t => t.RunwayKey, StringComparer.Ordinal);
        foreach (IGrouping<string, ArrivalTrack> runway in byRunway)
        {
            order[runway.Key] = [.. runway.OrderBy(t => t.TouchdownSeconds).ThenBy(t => t.Key, StringComparer.Ordinal).Select(t => t.Key)];
        }

        return order;
    }

    private bool TryOnFinal(AircraftState aircraft, [NotNullWhen(true)] out RunwayInfo? runway, out FinalCourseFrame frame, out double distanceNm)
    {
        runway = aircraft.Phases?.AssignedRunway;
        frame = default;
        distanceNm = 0;
        bool finalPhase = aircraft.Phases?.CurrentPhase is FinalApproachPhase or LandingPhase { TouchdownPosition: null };
        if (!finalPhase || aircraft.IsOnGround || (runway is null))
        {
            return false;
        }

        frame = FinalCourseFrame.From(runway);
        distanceNm = frame.DistanceToThresholdNm(aircraft.Position);
        return (distanceNm > 0) && (distanceNm <= options.MaxFinalNm);
    }

    private void ObserveLifecycle(AircraftState aircraft, double elapsedSeconds)
    {
        if (!_latestKey.TryGetValue(aircraft.Callsign, out string? key))
        {
            return;
        }

        ArrivalTrack track = _arrivals[key];
        Phase? phase = aircraft.Phases?.CurrentPhase;
        if ((track.TouchdownSeconds is null) && (phase is LandingPhase { TouchdownPosition: not null }))
        {
            track.TouchdownSeconds = elapsedSeconds;
        }

        if ((phase is GoAroundPhase) && _onFinalSinceGoAround.Remove(aircraft.Callsign))
        {
            track.GoArounds++;
        }
    }

    private string EnsureTrack(AircraftState aircraft, FinalCourseFrame frame, double distanceNm, double elapsedSeconds)
    {
        _onFinalSinceGoAround.Add(aircraft.Callsign);
        // A runway change (a sidestep) starts a new arrival key, so its pairs start fresh trackers of the right kind.
        if (
            _onFinalLastSample.Contains(aircraft.Callsign)
            && _latestKey.TryGetValue(aircraft.Callsign, out string? current)
            && (_arrivals[current].RunwayKey == frame.RunwayKey)
        )
        {
            return current;
        }

        int visit = _visits.GetValueOrDefault(aircraft.Callsign) + 1;
        _visits[aircraft.Callsign] = visit;
        string key = visit == 1 ? aircraft.Callsign : $"{aircraft.Callsign}#{visit}";
        _arrivals[key] = new ArrivalTrack(key, aircraft.AircraftType, catalog.Lookup(aircraft.Callsign), frame)
        {
            FirstOnFinalSeconds = elapsedSeconds,
            FirstOnFinalDistanceNm = distanceNm,
        };
        _latestKey[aircraft.Callsign] = key;
        return key;
    }

    private void ObservePairs(List<(OnFinalSample Sample, RunwayInfo Runway)> onFinal, double elapsedSeconds)
    {
        for (int i = 0; i < onFinal.Count; i++)
        {
            for (int j = i + 1; j < onFinal.Count; j++)
            {
                bool inOrder = string.CompareOrdinal(onFinal[i].Sample.Key, onFinal[j].Sample.Key) < 0;
                (OnFinalSample Sample, RunwayInfo Runway) a = inOrder ? onFinal[i] : onFinal[j];
                (OnFinalSample Sample, RunwayInfo Runway) b = inOrder ? onFinal[j] : onFinal[i];
                if ((TrackerFor(a, b) is { } tracker) && (tracker.Observe(new PairSample(elapsedSeconds, a.Sample, b.Sample)) is { } overtake))
                {
                    _overtakes.Add(overtake);
                }
            }
        }
    }

    private ArrivalPairTracker? TrackerFor((OnFinalSample Sample, RunwayInfo Runway) a, (OnFinalSample Sample, RunwayInfo Runway) b)
    {
        (string, string) key = (a.Sample.Key, b.Sample.Key);
        if (_pairs.TryGetValue(key, out ArrivalPairTracker? tracker))
        {
            return tracker;
        }

        string? kind =
            a.Sample.Frame.RunwayKey == b.Sample.Frame.RunwayKey ? PairRecord.InTrailKind
            : RelationFor(a.Runway, b.Runway) is not null ? PairRecord.ParallelKind
            : null;
        if (kind is null)
        {
            return null;
        }

        tracker = new ArrivalPairTracker(kind, a.Sample.Key, b.Sample.Key);
        _pairs[key] = tracker;
        return tracker;
    }

    private RunwayRelation? RelationFor(RunwayInfo x, RunwayInfo y)
    {
        string xKey = FinalCourseFrame.From(x).RunwayKey;
        string yKey = FinalCourseFrame.From(y).RunwayKey;
        bool inOrder = string.CompareOrdinal(xKey, yKey) < 0;
        (RunwayInfo first, RunwayInfo second) = inOrder ? (x, y) : (y, x);
        (string, string) key = inOrder ? (xKey, yKey) : (yKey, xKey);
        if (_relations.TryGetValue(key, out RunwayRelation? cached))
        {
            return cached;
        }

        RunwayRelation? relation = FinalCourseFrame.Relate(first, second);
        _relations[key] = relation;
        if (relation is { } r)
        {
            _relationRecords[key] = new RunwayRelationRecord
            {
                RunwayA = key.Item1,
                RunwayB = key.Item2,
                CenterlineSeparationNm = r.CenterlineSeparationNm,
                ThresholdOffsetNm = r.ThresholdOffsetNm,
            };
        }

        return relation;
    }

    /// <summary>One arrival's running record.</summary>
    private sealed class ArrivalTrack(string key, string aircraftType, ArrivalSpawn spawn, FinalCourseFrame frame)
    {
        public string Key { get; } = key;

        public FinalCourseFrame Frame { get; } = frame;

        public string RunwayKey => Frame.RunwayKey;

        public required double FirstOnFinalSeconds { get; init; }

        public required double FirstOnFinalDistanceNm { get; init; }

        public double? TouchdownSeconds { get; set; }

        public int GoArounds { get; set; }

        public ArrivalRecord ToRecord() =>
            new()
            {
                Callsign = Key,
                Type = aircraftType,
                Cwt = ArrivalClassification.Cwt(aircraftType),
                WakeClass = ArrivalClassification.WakeClass(aircraftType).ToString(),
                HeavyOrB757 = ArrivalClassification.IsHeavyOrB757(aircraftType),
                Airport = Frame.AirportId,
                Runway = Frame.Designator,
                SpawnKind = spawn.Kind,
                SpawnDelaySeconds = spawn.SpawnDelaySeconds,
                FirstOnFinalSeconds = FirstOnFinalSeconds,
                FirstOnFinalDistanceNm = FirstOnFinalDistanceNm,
                TouchdownSeconds = TouchdownSeconds,
                GoArounds = GoArounds,
            };
    }

    /// <summary>Orders (a, b) key pairs ordinally, first by a then by b.</summary>
    private sealed class OrdinalPairComparer : IComparer<(string A, string B)>
    {
        public static readonly OrdinalPairComparer Instance = new();

        public int Compare((string A, string B) x, (string A, string B) y)
        {
            int first = string.CompareOrdinal(x.A, y.A);
            return first != 0 ? first : string.CompareOrdinal(x.B, y.B);
        }
    }
}
