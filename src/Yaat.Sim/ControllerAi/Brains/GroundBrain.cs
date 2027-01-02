using Yaat.Sim.ControllerAi.Rules;

namespace Yaat.Sim.ControllerAi.Brains;

/// <summary>
/// The AI Ground position: answers pushback (with a recorded push off the stand), ready-to-taxi and taxi-in requests,
/// clears (or asks Local for) runway crossings along the way, releases (or asks Local for) aircraft held short of a taxiway stretch it
/// borrows, answers a pilot who gives way to traffic that has stopped, and hands departures to the tower before the hold-short —
/// all as canonical commands through the sink, paced like a real frequency. The watchdog rules run first, unpaced, so a
/// stuck or unanswered aircraft is reported whatever the decision rules are doing. The decisions then walk the tick's
/// request queue (<see cref="GroundRequestQueue"/>), most urgent and earliest asker first (every pushback answer decided
/// before the walk, so a held push's reservation holds a taxi request wherever it is queued). The hand-off to Local is served
/// from that queue too, after runway exits and crossings. After the queue, the pilot of an aircraft the position has given up on is
/// stood by (<see cref="GivenUpRule"/>). Per-aircraft memos remember what was issued and what is awaited;
/// last tick's outcomes settle them before any rule runs.
/// </summary>
public sealed class GroundBrain : IPositionBrain
{
    private readonly IDecisionRule[] _watchdogs =
    [
        new StuckAircraftRule(),
        new UnansweredPilotRequestRule(),
        new LongWaitRule(),
        new ConflictAlertInAiJurisdictionRule(),
    ];
    private readonly HandToLocalRule _handToLocal = new();
    private readonly PushOffStandRule _pushOffStand = new();
    private readonly AnswerTaxiOutRule _taxiOut = new();
    private readonly RunwayCrossingRule _crossing = new();
    private readonly BorrowStretchRule _stretch = new();
    private readonly AnswerTaxiInRule _taxiIn = new();
    private readonly AnswerStoppedGiveWayRule _stoppedGiveWay = new();
    private readonly GivenUpRule _givenUp = new();
    private readonly IQueueServingRule[] _servers;
    private readonly AircraftMemos _memos;
    private readonly GroundWaitGraph _waitGraph = new();
    private readonly DeparturePosition _nextPositions = new();

    public GroundBrain(AiPositionConfig position)
    {
        Position = position;
        _memos = new AircraftMemos(position);
        _servers = [_pushOffStand, _taxiOut, _crossing, _stretch, _taxiIn, _stoppedGiveWay, _handToLocal];
    }

    public AiPositionConfig Position { get; }

    /// <summary>The per-aircraft memos, for tests and the decision log.</summary>
    public IReadOnlyDictionary<string, AiAircraftMemo> Memos => _memos.ByCallsign;

    /// <summary>The callsigns the position has <paramref name="callsign"/> wait for now, in no order, for reports.</summary>
    public IEnumerable<string> WaitsOf(string callsign) => _waitGraph.WaitsOf(callsign);

    public void Tick(AiTickContext context)
    {
        IReadOnlySet<string> present = _memos.KeepPresent(context);
        _waitGraph.KeepOnly(present);

        _memos.SettleOutcomes(context);
        foreach (AircraftState aircraft in context.Snapshot)
        {
            _memos.ByCallsign.GetValueOrDefault(aircraft.Callsign)?.ForgetInstalledTaxi(aircraft);
        }

        var scope = new AiRuleScope
        {
            Tick = context,
            Position = Position,
            Jurisdiction = context.View.Jurisdiction(Position),
            Memos = _memos.ByCallsign,
            Pacing = _memos.Pacing,
            Desk = _memos.Desk,
            Waits = _waitGraph,
            NextPositions = _nextPositions,
        };
        foreach (IDecisionRule rule in _watchdogs)
        {
            context.CurrentRule = rule.Name;
            rule.Evaluate(scope);
        }

        ServeQueue(scope);

        context.CurrentRule = _givenUp.Name;
        _givenUp.Evaluate(scope);
    }

    /// <summary>
    /// Serves the tick's request queue in order: every serving rule's own pass work first, then each entry by the rule that
    /// owns it (the pacing lets only the first transmission through), then every rule's close. Every pushback answer, and so
    /// each held push's reservation, is decided after the begins and before the first entry is served
    /// (<see cref="PushOffStandRule.DecideHolds"/>), so a reservation holds a taxi request ahead of it in the queue, an
    /// age-promoted one included; which requests it can hold is the hold check's own (<see cref="Yaat.ControllerAi.Rules.ReservedHold.Judge"/>).
    /// Each answer is still said at its own entry.
    /// </summary>
    private void ServeQueue(AiRuleScope scope)
    {
        // Ranked before the first rule reads it, so that a throw while ranking is laid to no rule.
        scope.Tick.CurrentRule = null;
        _ = scope.GroundQueue;
        foreach (IQueueServingRule rule in _servers)
        {
            scope.Tick.CurrentRule = rule.Name;
            rule.BeginPass(scope);
        }

        scope.Tick.CurrentRule = _pushOffStand.Name;
        _pushOffStand.DecideHolds(scope);
        foreach (QueuedRequest entry in scope.GroundQueue.Entries)
        {
            scope.Tick.CurrentRule = OwnerOf(entry.Kind).Name;
            OwnerOf(entry.Kind).Serve(scope, entry);
        }

        foreach (IQueueServingRule rule in _servers)
        {
            scope.Tick.CurrentRule = rule.Name;
            rule.EndPass(scope);
        }
    }

    private IQueueServingRule OwnerOf(QueuedRequestKind kind) =>
        kind switch
        {
            QueuedRequestKind.Pushback => _pushOffStand,
            QueuedRequestKind.TaxiOut => _taxiOut,
            QueuedRequestKind.Crossing => _crossing,
            QueuedRequestKind.Stretch => _stretch,
            QueuedRequestKind.TaxiIn => _taxiIn,
            QueuedRequestKind.StoppedGiveWay => _stoppedGiveWay,
            QueuedRequestKind.Transfer => _handToLocal,
            _ => throw new InvalidOperationException($"no Ground rule serves {kind} entries"),
        };

    public void Reset()
    {
        _memos.Clear();
        _nextPositions.Reset();
        _pushOffStand.Reset();
        _taxiOut.Reset();
        _taxiIn.Reset();
        _stoppedGiveWay.Reset();
        _waitGraph.Reset();
    }
}
