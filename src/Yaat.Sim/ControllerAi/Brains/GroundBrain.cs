using Yaat.Sim.ControllerAi.Rules;

namespace Yaat.Sim.ControllerAi.Brains;

/// <summary>
/// The AI Ground position: answers pushback (with a recorded push off the stand), ready-to-taxi and taxi-in requests,
/// clears (or asks Local for) runway crossings along the way, and hands departures to the tower before the hold-short —
/// all as canonical commands through the sink, paced like a real frequency. The watchdog rules run first, unpaced, so a
/// stuck or unanswered aircraft is reported whatever the decision rules are doing. The decisions then walk the tick's
/// request queue (<see cref="GroundRequestQueue"/>), most urgent and earliest asker first (every pushback answer decided
/// before the walk, so a held push's reservation holds a taxi request wherever it is queued). The hand-off to Local is served
/// from that queue too, after runway exits and crossings. Per-aircraft memos remember what was issued and what is awaited;
/// last tick's outcomes settle them before any rule runs.
/// </summary>
public sealed class GroundBrain : IPositionBrain
{
    private readonly IDecisionRule[] _watchdogs =
    [
        new StuckAircraftRule(),
        new UnansweredPilotRequestRule(),
        new ConflictAlertInAiJurisdictionRule(),
    ];
    private readonly HandToLocalRule _handToLocal = new();
    private readonly PushOffStandRule _pushOffStand = new();
    private readonly AnswerTaxiOutRule _taxiOut = new();
    private readonly RunwayCrossingRule _crossing = new();
    private readonly AnswerTaxiInRule _taxiIn = new();
    private readonly IQueueServingRule[] _servers;
    private readonly Dictionary<string, AiAircraftMemo> _memos = new(StringComparer.Ordinal);
    private readonly AiPacing _pacing = new();
    private readonly GroundWaitGraph _waitGraph = new();

    public GroundBrain(AiPositionConfig position)
    {
        Position = position;
        _servers = [_pushOffStand, _taxiOut, _crossing, _taxiIn, _handToLocal];
    }

    public AiPositionConfig Position { get; }

    /// <summary>The per-aircraft memos, for tests and the decision log.</summary>
    public IReadOnlyDictionary<string, AiAircraftMemo> Memos => _memos;

    public void Tick(AiTickContext context)
    {
        _pacing.BeginTick();
        var present = new HashSet<string>(context.Snapshot.Select(ac => ac.Callsign), StringComparer.Ordinal);
        foreach (string? callsign in _memos.Keys.Where(c => !present.Contains(c)).ToList())
        {
            _memos.Remove(callsign);
        }

        _waitGraph.KeepOnly(present);

        SettleOutcomes(context);
        foreach (AircraftState aircraft in context.Snapshot)
        {
            _memos.GetValueOrDefault(aircraft.Callsign)?.ForgetInstalledTaxi(aircraft);
        }

        var scope = new AiRuleScope
        {
            Tick = context,
            Position = Position,
            Jurisdiction = context.View.Jurisdiction(Position),
            Memos = _memos,
            Pacing = _pacing,
            Waits = _waitGraph,
        };
        foreach (IDecisionRule rule in _watchdogs)
        {
            rule.Evaluate(scope);
        }

        ServeQueue(scope);
    }

    /// <summary>
    /// Serves the tick's request queue in order: every serving rule's own pass work first, then each entry by the rule that
    /// owns it (the pacing lets only the first transmission through), then every rule's close. Every pushback answer, and so
    /// each held push's reservation, is decided after the begins and before the first entry is served
    /// (<see cref="PushOffStandRule.DecideHolds"/>), so a reservation holds a taxi request ahead of it in the queue, an
    /// age-promoted one included; which requests it can hold is the hold check's own (<see cref="GroundReservations.TakenBy"/>).
    /// Each answer is still said at its own entry.
    /// </summary>
    private void ServeQueue(AiRuleScope scope)
    {
        foreach (IQueueServingRule rule in _servers)
        {
            rule.BeginPass(scope);
        }

        _pushOffStand.DecideHolds(scope);
        foreach (QueuedRequest entry in scope.GroundQueue.Entries)
        {
            OwnerOf(entry.Kind).Serve(scope, entry);
        }

        foreach (IQueueServingRule rule in _servers)
        {
            rule.EndPass(scope);
        }
    }

    private IQueueServingRule OwnerOf(QueuedRequestKind kind) =>
        kind switch
        {
            QueuedRequestKind.Pushback => _pushOffStand,
            QueuedRequestKind.TaxiOut => _taxiOut,
            QueuedRequestKind.Crossing => _crossing,
            QueuedRequestKind.TaxiIn => _taxiIn,
            QueuedRequestKind.Transfer => _handToLocal,
            _ => throw new InvalidOperationException($"no Ground rule serves {kind} entries"),
        };

    public void Reset()
    {
        _memos.Clear();
        _pacing.Reset();
        _handToLocal.Reset();
        _pushOffStand.Reset();
        _taxiOut.Reset();
        _taxiIn.Reset();
        _waitGraph.Reset();
    }

    /// <summary>
    /// Matches the host's outcomes to the in-flight memos; an in-flight command whose outcome never arrived by its
    /// effect deadline counts as rejected, so the brain never waits on it forever.
    /// </summary>
    private void SettleOutcomes(AiTickContext context)
    {
        foreach (AiCommandOutcome outcome in context.Outcomes)
        {
            if (!string.Equals(outcome.Request.From.PositionId, Position.PositionId, StringComparison.Ordinal))
            {
                continue;
            }

            if (
                _memos.TryGetValue(outcome.Request.Callsign, out AiAircraftMemo? memo)
                && memo.InFlight is { } inFlight
                && Matches(inFlight, outcome.Request)
            )
            {
                memo.Complete(outcome.Success, context.ElapsedSeconds);
            }
        }

        foreach ((string? callsign, AiAircraftMemo? memo) in _memos.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (memo.InFlight is { } stale && (context.ElapsedSeconds > memo.EffectDeadlineSeconds))
            {
                context.Anomalies.Record(
                    AiAnomalyKind.CommandRejected,
                    Position.PositionId,
                    callsign,
                    context.ElapsedSeconds,
                    $"{stale.Canonical}: no outcome by the effect deadline ({stale.Intent.Rule})"
                );
                memo.Complete(success: false, context.ElapsedSeconds);
            }
        }
    }

    private static bool Matches(AiCommandRequest inFlight, AiCommandRequest reported) =>
        ReferenceEquals(inFlight, reported)
        || (
            string.Equals(inFlight.Callsign, reported.Callsign, StringComparison.Ordinal)
            && string.Equals(inFlight.Canonical, reported.Canonical, StringComparison.Ordinal)
        );
}
