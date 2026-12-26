namespace Yaat.Sim.Soak.Detectors;

/// <summary>
/// Tier C: the sim's own separation alerts, with no minima of its own. One instance watches the STARS conflict-alert set
/// (<see cref="ConflictAlertId"/>) and another the ERAM conflict set (<see cref="EramConflictId"/>). Each pair is one
/// Advisory condition keyed by the conflict's id, owned by no aircraft (both callsigns are in the message): opened the
/// first second the pair is in the set, updated every second it stays, and closed at the last second it was seen once it
/// leaves. A pair whose two flight plans are both VFR is tagged " (VFR-VFR)". Suppressed alerts still count.
/// </summary>
public sealed class SeparationDetector : ISoakDetector
{
    public const string ConflictAlertId = "conflict-alert";
    public const string EramConflictId = "eram-conflict";
    public const string VfrPairTag = " (VFR-VFR)";

    private readonly FindingAggregator _aggregator;
    private readonly string _label;
    private readonly Func<SoakTickContext, IEnumerable<ConflictPair>> _pairs;
    private readonly SortedDictionary<string, double> _lastSeen = new(StringComparer.Ordinal);

    private SeparationDetector(FindingAggregator aggregator, string id, string label, Func<SoakTickContext, IEnumerable<ConflictPair>> pairs)
    {
        _aggregator = aggregator;
        Id = id;
        _label = label;
        _pairs = pairs;
    }

    public string Id { get; }

    public SoakTier Tier => SoakTier.Advisory;

    /// <summary>The detector over the STARS conflict-alert pairs (<see cref="SoakTickContext.Conflicts"/>).</summary>
    public static SeparationDetector ConflictAlert(FindingAggregator aggregator) =>
        new(aggregator, ConflictAlertId, "conflict alert", ctx => ctx.Conflicts.Select(c => new ConflictPair(c.Id, c.CallsignA, c.CallsignB)));

    /// <summary>The detector over the ERAM conflict pairs (<see cref="SoakTickContext.EramConflicts"/>).</summary>
    public static SeparationDetector EramConflict(FindingAggregator aggregator) =>
        new(aggregator, EramConflictId, "ERAM conflict", ctx => ctx.EramConflicts.Select(c => new ConflictPair(c.Id, c.CallsignA, c.CallsignB)));

    public void Observe(SoakTickContext ctx)
    {
        Dictionary<string, AircraftState>? byCallsign = null;
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (ConflictPair pair in _pairs(ctx).OrderBy(p => p.Id, StringComparer.Ordinal))
        {
            if (!present.Add(pair.Id))
            {
                continue;
            }

            if (_lastSeen.ContainsKey(pair.Id))
            {
                _aggregator.Update(new SoakConditionUpdate(Id, pair.Id, ctx.ElapsedSeconds, null, null, null));
            }
            else
            {
                byCallsign ??= SoakSnapshot.IndexByCallsign(ctx.Snapshot);
                _aggregator.Open(new SoakConditionOpen(Id, pair.Id, null, Tier, ctx.ElapsedSeconds, Message(pair, byCallsign), null, null));
            }

            _lastSeen[pair.Id] = ctx.ElapsedSeconds;
        }

        CloseAbsent(present);
    }

    public void Finish(SoakTickContext ctx) => CloseAbsent(new HashSet<string>(StringComparer.Ordinal));

    private void CloseAbsent(HashSet<string> present)
    {
        List<string> gone = [.. _lastSeen.Keys.Where(id => !present.Contains(id))];
        foreach (string id in gone)
        {
            _aggregator.Close(Id, id, _lastSeen[id]);
            _lastSeen.Remove(id);
        }
    }

    private string Message(ConflictPair pair, Dictionary<string, AircraftState> byCallsign)
    {
        string text = $"{_label}: {pair.CallsignA} / {pair.CallsignB}";
        return (IsVfr(pair.CallsignA, byCallsign) && IsVfr(pair.CallsignB, byCallsign)) ? text + VfrPairTag : text;
    }

    private static bool IsVfr(string callsign, Dictionary<string, AircraftState> byCallsign) =>
        byCallsign.TryGetValue(callsign, out AircraftState? aircraft) && aircraft.FlightPlan.IsVfr;

    private readonly record struct ConflictPair(string Id, string CallsignA, string CallsignB);
}
