using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Soak.Detectors;

/// <summary>
/// Tier A: captured sim-log records at Error or above. One HardFailure condition per (level, category, message
/// template), owned by no aircraft: the first record opens it with its formatted message and the exception's first line,
/// later records with the same key update its count and last-seen time, and Finish closes every open key. Warnings and
/// below are ignored. Records within a second are handled in (category, template, message) ordinal order, then arrival
/// order.
/// </summary>
public sealed class SimLogErrorDetector(FindingAggregator aggregator) : ISoakDetector
{
    public const string DetectorId = "simlog-error";
    private const string CountUnit = "records";

    private readonly SortedDictionary<string, ErrorKey> _open = new(StringComparer.Ordinal);

    public string Id => DetectorId;

    public SoakTier Tier => SoakTier.HardFailure;

    public void Observe(SoakTickContext ctx)
    {
        foreach (CapturedLogRecord record in OrderedErrors(ctx.LogRecords))
        {
            ObserveRecord(record, ctx.ElapsedSeconds);
        }
    }

    public void Finish(SoakTickContext ctx)
    {
        foreach (string subject in _open.Keys)
        {
            aggregator.Close(DetectorId, subject, ctx.ElapsedSeconds);
        }

        _open.Clear();
    }

    private static IEnumerable<CapturedLogRecord> OrderedErrors(IReadOnlyList<CapturedLogRecord> records) =>
        records
            .Where(r => r.Level >= LogLevel.Error)
            .OrderBy(r => r.Category, StringComparer.Ordinal)
            .ThenBy(r => r.Template, StringComparer.Ordinal)
            .ThenBy(r => r.Message, StringComparer.Ordinal);

    private static string Subject(CapturedLogRecord record) => $"{record.Level}|{record.Category}|{record.Template}";

    private static string Message(CapturedLogRecord record)
    {
        if (string.IsNullOrEmpty(record.ExceptionText))
        {
            return record.Message;
        }

        return $"{record.Message}: {FirstLine(record.ExceptionText)}";
    }

    private static string FirstLine(string text)
    {
        int end = text.IndexOfAny('\r', '\n');
        return end < 0 ? text : text[..end];
    }

    private void ObserveRecord(CapturedLogRecord record, double now)
    {
        string subject = Subject(record);
        if (_open.TryGetValue(subject, out ErrorKey? state))
        {
            state.Increment();
            aggregator.Update(new SoakConditionUpdate(DetectorId, subject, now, state.Count, null, null));
            return;
        }

        state = new ErrorKey();
        _open[subject] = state;
        aggregator.Open(new SoakConditionOpen(DetectorId, subject, null, Tier, now, Message(record), CountUnit, null));
        aggregator.Update(new SoakConditionUpdate(DetectorId, subject, now, state.Count, null, null));
    }

    private sealed class ErrorKey
    {
        public int Count { get; private set; } = 1;

        public void Increment() => Count++;
    }
}
