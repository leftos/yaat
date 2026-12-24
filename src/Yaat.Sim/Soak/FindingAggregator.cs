using System.Globalization;

namespace Yaat.Sim.Soak;

/// <summary>
/// The condition model and finding sink of the soak harness. Detectors open, update and close conditions keyed by
/// (detectorId, subjectKey); one condition becomes one finding with its first/last time, duration, peak value and
/// attached occurrences. Enforces the grace period (non-HardFailure conditions opened before 10 s are held and start at
/// t = 10 if still open), the per-detector cap (applied when a condition closes) and the per-aircraft cap; synthesizes
/// one "suppressed N further findings" finding per capped detector and capped aircraft at Finish. Deterministic: no
/// RNG, no wall clock, ordinal ordering only.
/// </summary>
public sealed class FindingAggregator
{
    public const int MaxFindingsPerDetector = 100;
    public const int MaxFindingsPerAircraftSubject = 3;
    public const double GraceSeconds = 10.0;

    private readonly Dictionary<(string DetectorId, string SubjectKey), OpenCondition> _open = [];
    private readonly Dictionary<(string DetectorId, string SubjectKey), PendingCondition> _pending = [];
    private readonly HashSet<(string DetectorId, string SubjectKey)> _suppressedOpen = [];
    private readonly List<SoakFinding> _findings = [];
    private readonly Dictionary<string, int> _storedByDetector = new(StringComparer.Ordinal);
    private readonly Dictionary<string, SoakTier> _tiers = new(StringComparer.Ordinal);
    private readonly Dictionary<(string DetectorId, string Aircraft), int> _aircraftOpens = [];
    private readonly Dictionary<string, int> _suppressedByDetector = new(StringComparer.Ordinal);
    private readonly Dictionary<(string DetectorId, string Aircraft), int> _suppressedByAircraft = [];
    private IReadOnlyList<SoakFinding>? _finished;
    private int _nextOrdinal;

    /// <summary>Conditions dropped because their detector already had <see cref="MaxFindingsPerDetector"/> stored findings.</summary>
    public IReadOnlyDictionary<string, int> SuppressedByDetector => _suppressedByDetector;

    /// <summary>
    /// Conditions dropped because their aircraft already had <see cref="MaxFindingsPerAircraftSubject"/> findings for that
    /// detector.
    /// </summary>
    public IReadOnlyDictionary<(string DetectorId, string Aircraft), int> SuppressedByAircraft => _suppressedByAircraft;

    /// <summary>
    /// Incremented once for every HardFailure or Progress condition that starts, through any path (Open, or a grace-held
    /// condition started later by Update or Close); never incremented for Advisory and never reset. A host compares it
    /// before and after a second's Observe calls to learn that a Hard or Progress condition started (to take a snapshot).
    /// </summary>
    public int HardOrProgressStarts { get; private set; }

    public void Open(SoakConditionOpen condition)
    {
        _tiers[condition.DetectorId] = condition.Tier;
        (string DetectorId, string SubjectKey) key = (condition.DetectorId, condition.SubjectKey);
        if (_open.ContainsKey(key) || _pending.ContainsKey(key) || _suppressedOpen.Contains(key))
        {
            return;
        }

        if ((condition.Tier != SoakTier.HardFailure) && (condition.AtSeconds < GraceSeconds))
        {
            _pending[key] = new PendingCondition(condition);
            return;
        }

        Start(condition, new PendingCondition(condition), condition.AtSeconds);
    }

    public void Update(SoakConditionUpdate update)
    {
        (string DetectorId, string SubjectKey) key = (update.DetectorId, update.SubjectKey);
        if (_open.TryGetValue(key, out OpenCondition? condition))
        {
            condition.Apply(update);
            return;
        }

        if (_pending.TryGetValue(key, out PendingCondition? pending))
        {
            UpdatePending(update, key, pending);
        }
    }

    public void Close(string detectorId, string subjectKey, double atSeconds)
    {
        (string DetectorId, string SubjectKey) key = (detectorId, subjectKey);
        if (_open.Remove(key, out OpenCondition? condition))
        {
            condition.Touch(atSeconds);
            Emit(condition);
            return;
        }

        if (_pending.Remove(key, out PendingCondition? pending))
        {
            ClosePending(key, pending, atSeconds);
            return;
        }

        _suppressedOpen.Remove(key);
    }

    /// <summary>
    /// Closes every condition still open at <paramref name="atSeconds"/>, turns all closed conditions into findings
    /// with deterministic ids and ordering, and appends the synthesized suppressed-findings. Idempotent.
    /// </summary>
    public IReadOnlyList<SoakFinding> Finish(double atSeconds)
    {
        if (_finished is not null)
        {
            return _finished;
        }

        CloseOpenConditions(atSeconds);
        AddSuppressedFindings(atSeconds);
        _finished =
        [
            .. _findings
                .OrderBy(f => f.DetectorId, StringComparer.Ordinal)
                .ThenBy(f => f.SimTimeFirst)
                .ThenBy(f => f.SubjectKey, StringComparer.Ordinal),
        ];
        return _finished;
    }

    private void UpdatePending(SoakConditionUpdate update, (string DetectorId, string SubjectKey) key, PendingCondition pending)
    {
        if (update.AtSeconds < GraceSeconds)
        {
            pending.Apply(update);
            return;
        }

        _pending.Remove(key);
        if (Start(pending.Open, pending, GraceSeconds))
        {
            _open[key].Apply(update);
        }
    }

    private void ClosePending((string DetectorId, string SubjectKey) key, PendingCondition pending, double atSeconds)
    {
        if ((atSeconds < GraceSeconds) || !Start(pending.Open, pending, GraceSeconds))
        {
            return;
        }

        OpenCondition started = _open[key];
        _open.Remove(key);
        started.Touch(atSeconds);
        Emit(started);
    }

    private bool Start(SoakConditionOpen open, PendingCondition state, double startAt)
    {
        (string DetectorId, string SubjectKey) key = (open.DetectorId, open.SubjectKey);
        if ((open.Aircraft is { } aircraft) && !TryReserveAircraftSlot(key, aircraft))
        {
            return false;
        }

        if (open.Tier != SoakTier.Advisory)
        {
            HardOrProgressStarts++;
        }

        _open[key] = new OpenCondition(open, startAt, state.Message, state.PeakValue, state.Occurrences);
        return true;
    }

    private bool TryReserveAircraftSlot((string DetectorId, string SubjectKey) key, string aircraft)
    {
        (string DetectorId, string Aircraft) capKey = (key.DetectorId, aircraft);
        int opens = _aircraftOpens.GetValueOrDefault(capKey);
        if (opens >= MaxFindingsPerAircraftSubject)
        {
            if (_suppressedOpen.Add(key))
            {
                _suppressedByAircraft[capKey] = _suppressedByAircraft.GetValueOrDefault(capKey) + 1;
            }

            return false;
        }

        _aircraftOpens[capKey] = opens + 1;
        return true;
    }

    private void Emit(OpenCondition condition)
    {
        int stored = _storedByDetector.GetValueOrDefault(condition.DetectorId);
        if (stored >= MaxFindingsPerDetector)
        {
            _suppressedByDetector[condition.DetectorId] = _suppressedByDetector.GetValueOrDefault(condition.DetectorId) + 1;
            return;
        }

        _storedByDetector[condition.DetectorId] = stored + 1;
        _findings.Add(ToFinding(condition, ++_nextOrdinal));
    }

    private void CloseOpenConditions(double atSeconds)
    {
        List<(string DetectorId, string SubjectKey)> openKeys =
        [
            .. _open.Keys.OrderBy(k => k.DetectorId, StringComparer.Ordinal).ThenBy(k => k.SubjectKey, StringComparer.Ordinal),
        ];
        foreach ((string detectorId, string subjectKey) in openKeys)
        {
            Close(detectorId, subjectKey, atSeconds);
        }

        List<(string DetectorId, string SubjectKey)> pendingKeys =
        [
            .. _pending.Keys.OrderBy(k => k.DetectorId, StringComparer.Ordinal).ThenBy(k => k.SubjectKey, StringComparer.Ordinal),
        ];
        foreach ((string detectorId, string subjectKey) in pendingKeys)
        {
            Close(detectorId, subjectKey, atSeconds);
        }
    }

    private void AddSuppressedFindings(double atSeconds)
    {
        foreach ((string detectorId, int count) in _suppressedByDetector.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList())
        {
            if (count > 0)
            {
                AddSuppressed(new SuppressedCore(detectorId, "suppressed", [], count), atSeconds);
            }
        }

        List<KeyValuePair<(string DetectorId, string Aircraft), int>> aircraftSuppressed =
        [
            .. _suppressedByAircraft.OrderBy(kv => kv.Key.DetectorId, StringComparer.Ordinal).ThenBy(kv => kv.Key.Aircraft, StringComparer.Ordinal),
        ];
        foreach (KeyValuePair<(string DetectorId, string Aircraft), int> entry in aircraftSuppressed)
        {
            AddSuppressed(new SuppressedCore(entry.Key.DetectorId, entry.Key.Aircraft, [entry.Key.Aircraft], entry.Value), atSeconds);
        }
    }

    private void AddSuppressed(SuppressedCore core, double atSeconds)
    {
        SoakTier tier = _tiers.GetValueOrDefault(core.DetectorId, SoakTier.Progress);
        _findings.Add(
            new SoakFinding(
                Id: Ordinal(++_nextOrdinal),
                DetectorId: core.DetectorId,
                Tier: tier,
                Severity: SeverityFor(tier),
                SubjectKey: core.SubjectKey,
                SimTimeFirst: atSeconds,
                SimTimeLast: atSeconds,
                DurationSeconds: 0,
                PeakValue: null,
                PeakUnit: null,
                Stack: null,
                Message: $"suppressed {core.Count} further findings",
                Aircraft: core.Aircraft,
                Occurrences: []
            )
        );
    }

    private static SoakFinding ToFinding(OpenCondition condition, int ordinal) =>
        new(
            Id: Ordinal(ordinal),
            DetectorId: condition.DetectorId,
            Tier: condition.Tier,
            Severity: SeverityFor(condition.Tier),
            SubjectKey: condition.SubjectKey,
            SimTimeFirst: condition.FirstAt,
            SimTimeLast: condition.LastAt,
            DurationSeconds: condition.LastAt - condition.FirstAt,
            PeakValue: condition.PeakValue,
            PeakUnit: condition.PeakUnit,
            Stack: condition.Stack,
            Message: condition.Message,
            Aircraft: condition.Aircraft is null ? [] : [condition.Aircraft],
            Occurrences: [.. condition.Occurrences]
        );

    private static string SeverityFor(SoakTier tier) =>
        tier switch
        {
            SoakTier.HardFailure => "Critical",
            SoakTier.Progress => "Warning",
            SoakTier.Advisory => "Advisory",
            _ => throw new ArgumentOutOfRangeException(nameof(tier), tier, "Unknown soak tier"),
        };

    private static string Ordinal(int ordinal) => ordinal.ToString("D6", CultureInfo.InvariantCulture);

    private sealed record SuppressedCore(string DetectorId, string SubjectKey, IReadOnlyList<string> Aircraft, int Count);

    private sealed class OpenCondition(SoakConditionOpen open, double firstAt, string message, double? peakValue, IEnumerable<string> occurrences)
    {
        public string DetectorId { get; } = open.DetectorId;

        public string SubjectKey { get; } = open.SubjectKey;

        public string? Aircraft { get; } = open.Aircraft;

        public SoakTier Tier { get; } = open.Tier;

        public double FirstAt { get; } = firstAt;

        public double LastAt { get; private set; } = firstAt;

        public string Message { get; private set; } = message;

        public double? PeakValue { get; private set; } = peakValue;

        public string? PeakUnit { get; } = open.PeakUnit;

        public string? Stack { get; } = open.Stack;

        public SortedSet<string> Occurrences { get; } = new(occurrences, StringComparer.Ordinal);

        public void Touch(double atSeconds)
        {
            if (atSeconds > LastAt)
            {
                LastAt = atSeconds;
            }
        }

        public void Apply(SoakConditionUpdate update)
        {
            Touch(update.AtSeconds);
            if (update.PeakValue is { } peak)
            {
                ObservePeak(peak);
            }

            if (!string.IsNullOrEmpty(update.Message))
            {
                Message = update.Message;
            }

            if (update.Occurrence is { } occurrence)
            {
                Occurrences.Add(occurrence);
            }
        }

        private void ObservePeak(double value)
        {
            if ((PeakValue is null) || (value > PeakValue.Value))
            {
                PeakValue = value;
            }
        }
    }

    private sealed class PendingCondition(SoakConditionOpen open)
    {
        public SoakConditionOpen Open { get; } = open;

        public string Message { get; private set; } = open.Message;

        public double? PeakValue { get; private set; }

        public SortedSet<string> Occurrences { get; } = new(StringComparer.Ordinal);

        public void Apply(SoakConditionUpdate update)
        {
            if (update.PeakValue is { } peak)
            {
                PeakValue = ((PeakValue is null) || (peak > PeakValue.Value)) ? peak : PeakValue;
            }

            if (!string.IsNullOrEmpty(update.Message))
            {
                Message = update.Message;
            }

            if (update.Occurrence is { } occurrence)
            {
                Occurrences.Add(occurrence);
            }
        }
    }
}
