namespace Yaat.Sim.ControllerAi;

/// <summary>What the AI noticed going wrong. Only kinds some rule produces today are listed; add a kind with its producer.</summary>
public enum AiAnomalyKind
{
    /// <summary>The dispatcher rejected a command the AI issued.</summary>
    CommandRejected,

    /// <summary>An aircraft in a movement phase made no net progress for the watchdog window.</summary>
    StuckAircraft,

    /// <summary>
    /// A pilot request addressed to this position stayed open past the follow-up horizon, or a taxi request is held in a circle of
    /// waits this Ground position cannot break, or has no taxi route that can be put into words.
    /// </summary>
    UnansweredPilotRequest,

    /// <summary>
    /// A departure queue's front aircraft has stood at the departure bar past the watchdog window with others behind it. The subject is
    /// the runway end: one episode for the queue, in place of one for each aircraft in it.
    /// </summary>
    DepartureQueueStalled,

    /// <summary>
    /// A taxi request this Ground position has heard is still without a taxi long after its first ask, whatever was answered.
    /// </summary>
    LongWait,

    /// <summary>A handoff to or from this position stayed pending past the auto-accept delay plus a grace period.</summary>
    HandoffUnaccepted,

    /// <summary>A conflict alert fired on an aircraft in this position's jurisdiction.</summary>
    ConflictAlertInAiJurisdiction,

    /// <summary>A runway crossing this position asked Local to approve is still uncleared past the coordination timeout.</summary>
    CoordinationTimeout,

    /// <summary>
    /// The facility's runway knowledge met a wind it does not fit. A preference over its limits files this and its choice
    /// stands; a wind-form choice the usability gate refused falls to the generic rule. A configuration set for the session
    /// that the gate refuses is kept and filed too (a knowledge-file bug is a finding as well).
    /// </summary>
    KnowledgeConflict,

    /// <summary>
    /// A parked aircraft's pushback request this Ground position keeps answering "standby" with no end in sight: its stand
    /// has no push plan, or every target is unflyable or blocked by aircraft parked and waiting on it, or the push is still
    /// held <see cref="Rules.PushOffStandRule.PushbackHeldAgeSeconds"/> after its call was heard.
    /// The crew waits at the stand; the AI never forces the push.
    /// </summary>
    PushbackHeld,

    /// <summary>
    /// A rule of this position threw. The subject is the rule's name; the episode opens on its first throw and stays open, so a
    /// rule that throws every second is noticed once.
    /// </summary>
    RuleFailed,

    /// <summary>
    /// This position has given an aircraft of its jurisdiction up after repeated refusals and tells it nothing more: a person has to
    /// take it over. The detail is the last command refused and why. Open until the aircraft leaves the jurisdiction, is forgotten,
    /// or is at a parking stand with no pushback or taxi request open and no command waiting out the pilot's reaction delay.
    /// </summary>
    CommandAbandoned,

    /// <summary>
    /// An aircraft still stands at a hold short of a stretch that is free, a hold Ground does not know as its own and so never releases.
    /// The simulation says the line itself.
    /// </summary>
    ForgottenHold,
}

public enum AiAnomalyEventKind
{
    Opened,
    Closed,

    /// <summary>A point event (a rejected command): opened and closed in the same instant.</summary>
    Instant,
}

/// <summary>One anomaly transition, in the order it happened. <see cref="DurationSeconds"/> is set on Closed events.</summary>
public sealed record AiAnomalyEvent(
    AiAnomalyKind Kind,
    string PositionId,
    string SubjectKey,
    AiAnomalyEventKind Event,
    double AtSeconds,
    double? DurationSeconds,
    string Detail
);

/// <summary>
/// The scenario's anomaly ledger: an anomaly is an episode keyed by (kind, position, subject) that opens once, stays
/// open while the condition holds, and closes when it clears; <see cref="Drain"/> hands the host the transitions since
/// the last drain, in order. Never snapshotted — cleared on load and restore, and re-derived by the rules.
/// </summary>
public sealed class AiAnomalyLog
{
    private readonly Dictionary<(AiAnomalyKind Kind, string PositionId, string Subject), double> _open = [];
    private readonly List<AiAnomalyEvent> _pending = [];

    public int OpenCount => _open.Count;

    public bool IsOpen(AiAnomalyKind kind, string positionId, string subjectKey) => _open.ContainsKey((kind, positionId, subjectKey));

    /// <summary>The subjects currently open for a kind and position, in ordinal order (so callers close the vanished ones deterministically).</summary>
    public IReadOnlyList<string> OpenSubjects(AiAnomalyKind kind, string positionId) =>
        [.. _open.Keys.Where(k => k.Kind == kind && k.PositionId == positionId).Select(k => k.Subject).OrderBy(s => s, StringComparer.Ordinal)];

    /// <summary>Opens the episode unless it is already open.</summary>
    public void Open(AiAnomalyKind kind, string positionId, string subjectKey, double nowSeconds, string detail)
    {
        (AiAnomalyKind kind, string positionId, string subjectKey) key = (kind, positionId, subjectKey);
        if (_open.ContainsKey(key))
        {
            return;
        }

        _open[key] = nowSeconds;
        _pending.Add(new AiAnomalyEvent(kind, positionId, subjectKey, AiAnomalyEventKind.Opened, nowSeconds, null, detail));
    }

    /// <summary>Closes the episode when it is open; a no-op otherwise.</summary>
    public void Close(AiAnomalyKind kind, string positionId, string subjectKey, double nowSeconds)
    {
        (AiAnomalyKind kind, string positionId, string subjectKey) key = (kind, positionId, subjectKey);
        if (!_open.Remove(key, out double openedAt))
        {
            return;
        }

        _pending.Add(new AiAnomalyEvent(kind, positionId, subjectKey, AiAnomalyEventKind.Closed, nowSeconds, nowSeconds - openedAt, ""));
    }

    /// <summary>Records a point event that has no duration.</summary>
    public void Record(AiAnomalyKind kind, string positionId, string subjectKey, double nowSeconds, string detail) =>
        _pending.Add(new AiAnomalyEvent(kind, positionId, subjectKey, AiAnomalyEventKind.Instant, nowSeconds, 0, detail));

    /// <summary>The transitions since the previous drain, oldest first.</summary>
    public IReadOnlyList<AiAnomalyEvent> Drain()
    {
        var drained = _pending.ToList();
        _pending.Clear();
        return drained;
    }

    public void Clear()
    {
        _open.Clear();
        _pending.Clear();
    }
}

/// <summary>
/// How a room shows an anomaly to its people: the <see cref="Line"/> its terminal gets, and the <see cref="Note"/> of its bookmark,
/// which is the same each time the same problem comes back.
/// </summary>
public sealed record AiAnomalyReport
{
    private readonly string _phrase;
    private readonly string _detail;

    /// <summary>What the note names besides the phrase, for a kind that is about no single aircraft; null when it names nothing more.</summary>
    private readonly string? _subject;

    private AiAnomalyReport(AiAnomalyEvent anomaly, string phrase, string? callsign, string? subject)
    {
        _phrase = phrase;
        _detail = anomaly.Detail;
        _subject = subject;
        Callsign = callsign;
    }

    /// <summary>The aircraft the anomaly is about; null for one about a pair, a queue, an airport or a rule.</summary>
    public string? Callsign { get; }

    public static AiAnomalyReport Of(AiAnomalyEvent anomaly) =>
        anomaly.Kind switch
        {
            AiAnomalyKind.CommandRejected => new(anomaly, "command refused", anomaly.SubjectKey, null),
            AiAnomalyKind.StuckAircraft => new(anomaly, "aircraft not moving", anomaly.SubjectKey, null),
            AiAnomalyKind.UnansweredPilotRequest => new(anomaly, "pilot waiting without an answer", anomaly.SubjectKey, null),
            AiAnomalyKind.DepartureQueueStalled => new(anomaly, "departure queue not moving", null, anomaly.SubjectKey),
            AiAnomalyKind.LongWait => new(anomaly, "pilot waiting too long", anomaly.SubjectKey, null),
            AiAnomalyKind.HandoffUnaccepted => new(anomaly, "handoff not accepted", anomaly.SubjectKey, null),
            AiAnomalyKind.ConflictAlertInAiJurisdiction => new(anomaly, "conflict alert", null, anomaly.Detail),
            AiAnomalyKind.CoordinationTimeout => new(anomaly, "no answer from Tower", anomaly.SubjectKey, null),
            AiAnomalyKind.KnowledgeConflict => new(anomaly, "runway information disagrees", null, anomaly.SubjectKey),
            AiAnomalyKind.PushbackHeld => new(anomaly, "pushback held too long", anomaly.SubjectKey, null),
            AiAnomalyKind.RuleFailed => new(anomaly, "a rule failed", null, anomaly.SubjectKey),
            AiAnomalyKind.CommandAbandoned => new(anomaly, "gave up after repeated refusals", anomaly.SubjectKey, null),
            AiAnomalyKind.ForgottenHold => new(anomaly, "still holding short, the way is free", anomaly.SubjectKey, null),
            _ => throw new ArgumentOutOfRangeException(nameof(anomaly), anomaly.Kind, "No words for this anomaly kind"),
        };

    public string Line(string positionCallsign) => Joined($"{positionCallsign}: {_phrase}", _detail);

    public string Note(string positionCallsign) => Joined($"AI {positionCallsign}: {_phrase}", _subject);

    private static string Joined(string text, string? more) => string.IsNullOrEmpty(more) ? text : $"{text}: {more}";
}
