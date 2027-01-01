using System.Text;
using Yaat.Sim.ControllerAi;

namespace Yaat.Sim.Soak.Detectors;

/// <summary>
/// Tier B: maps the controller AI's anomaly ledger into Progress findings. <see cref="AiAnomalyKind.CommandRejected"/>
/// is deduplicated by (position, verb, reason template) with the callsigns attached as occurrences; the reason
/// template drops a trailing parenthesized suffix and replaces every digit run with '#'. PushbackHeld,
/// CoordinationTimeout, UnansweredPilotRequest, CommandAbandoned and ForgottenHold map one-to-one as open/close episodes owning their callsign.
/// StuckAircraft stays in the anomaly log only (the stuck-aircraft detector owns that condition), as do
/// DepartureQueueStalled and LongWait, which make no finding.
/// </summary>
public sealed class AiRejectionDetector(FindingAggregator aggregator) : ISoakDetector
{
    public const string DetectorId = "ai-rejection";

    private readonly SortedDictionary<string, double> _openRejections = new(StringComparer.Ordinal);

    public string Id => DetectorId;

    public SoakTier Tier => SoakTier.Progress;

    public void Observe(SoakTickContext ctx)
    {
        foreach (AiAnomalyEvent anomaly in Ordered(ctx.Anomalies))
        {
            ObserveAnomaly(anomaly);
        }
    }

    public void Finish(SoakTickContext ctx)
    {
        foreach ((string subject, double lastAt) in _openRejections)
        {
            aggregator.Close(DetectorId, subject, lastAt);
        }

        _openRejections.Clear();
    }

    private static IEnumerable<AiAnomalyEvent> Ordered(IReadOnlyList<AiAnomalyEvent> anomalies) =>
        anomalies
            .OrderBy(a => a.AtSeconds)
            .ThenBy(a => a.PositionId, StringComparer.Ordinal)
            .ThenBy(a => a.Kind.ToString(), StringComparer.Ordinal)
            .ThenBy(a => a.SubjectKey, StringComparer.Ordinal);

    private void ObserveAnomaly(AiAnomalyEvent anomaly)
    {
        switch (anomaly.Kind)
        {
            case AiAnomalyKind.CommandRejected:
                ObserveRejection(anomaly);
                break;
            case AiAnomalyKind.PushbackHeld:
            case AiAnomalyKind.CoordinationTimeout:
            case AiAnomalyKind.UnansweredPilotRequest:
            case AiAnomalyKind.CommandAbandoned:
            case AiAnomalyKind.ForgottenHold:
                ObserveProgressEpisode(anomaly);
                break;
            default:
                break;
        }
    }

    private void ObserveRejection(AiAnomalyEvent anomaly)
    {
        string subject = RejectionSubject(anomaly);
        aggregator.Open(
            new SoakConditionOpen(DetectorId, subject, null, Tier, anomaly.AtSeconds, $"{anomaly.PositionId}: {anomaly.Detail}", null, null)
        );
        aggregator.Update(new SoakConditionUpdate(DetectorId, subject, anomaly.AtSeconds, null, null, anomaly.SubjectKey));
        double lastAt = _openRejections.TryGetValue(subject, out double previous) ? Math.Max(previous, anomaly.AtSeconds) : anomaly.AtSeconds;
        _openRejections[subject] = lastAt;
    }

    private void ObserveProgressEpisode(AiAnomalyEvent anomaly)
    {
        string subject = $"{anomaly.PositionId}|{anomaly.Kind}|{anomaly.SubjectKey}";
        if (anomaly.Event == AiAnomalyEventKind.Closed)
        {
            aggregator.Close(DetectorId, subject, anomaly.AtSeconds);
            return;
        }

        aggregator.Open(
            new SoakConditionOpen(
                DetectorId,
                subject,
                anomaly.SubjectKey,
                Tier,
                anomaly.AtSeconds,
                $"{anomaly.PositionId} {anomaly.Kind}: {anomaly.Detail}",
                null,
                null
            )
        );
        aggregator.Update(new SoakConditionUpdate(DetectorId, subject, anomaly.AtSeconds, null, null, anomaly.SubjectKey));
        if (anomaly.Event == AiAnomalyEventKind.Instant)
        {
            aggregator.Close(DetectorId, subject, anomaly.AtSeconds);
        }
    }

    private static string RejectionSubject(AiAnomalyEvent anomaly)
    {
        int split = anomaly.Detail.IndexOf(": ", StringComparison.Ordinal);
        string canonical = split < 0 ? anomaly.Detail : anomaly.Detail[..split];
        string reason = split < 0 ? "" : anomaly.Detail[(split + 2)..];
        string[] words = canonical.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string verb = words.Length > 0 ? words[0] : "";
        return $"{anomaly.PositionId}|{verb}|{ReasonTemplate(reason)}";
    }

    private static string ReasonTemplate(string reason)
    {
        string text = reason.Trim();
        int open = text.LastIndexOf('(');
        if ((open >= 0) && text.EndsWith(')'))
        {
            text = text[..open].TrimEnd();
        }

        return ReplaceDigitRuns(text);
    }

    private static string ReplaceDigitRuns(string text)
    {
        var builder = new StringBuilder(text.Length);
        bool inDigits = false;
        foreach (char c in text)
        {
            if (char.IsAsciiDigit(c))
            {
                if (!inDigits)
                {
                    builder.Append('#');
                }

                inDigits = true;
            }
            else
            {
                builder.Append(c);
                inDigits = false;
            }
        }

        return builder.ToString();
    }
}
