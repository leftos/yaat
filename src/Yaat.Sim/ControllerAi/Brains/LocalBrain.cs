using Yaat.Sim.ControllerAi.Rules;

namespace Yaat.Sim.ControllerAi.Brains;

/// <summary>
/// The AI Local position: runs the watchdog rules over its jurisdiction, unpaced, answers Ground's runway-crossing requests on
/// the interphone (<see cref="ApproveCrossingRule"/>, 7110.65 §3-1-3), and hands each IFR departure off its
/// airport's runways to departure control about half a mile past the runway end (<see cref="HandToDepartureRule"/>,
/// 7110.65 §3-9-3.b.1), paced like a real frequency. Per-aircraft memos remember what was issued; last tick's outcomes
/// settle them before any rule runs.
/// </summary>
public sealed class LocalBrain(AiPositionConfig position) : IPositionBrain
{
    private readonly IDecisionRule[] _watchdogs =
    [
        new StuckAircraftRule(),
        new UnansweredPilotRequestRule(),
        new HandoffUnacceptedRule(),
        new ConflictAlertInAiJurisdictionRule(),
    ];
    private readonly ApproveCrossingRule _approveCrossing = new();
    private readonly HandToDepartureRule _handToDeparture = new();
    private readonly AircraftMemos _memos = new(position);

    public AiPositionConfig Position { get; } = position;

    /// <summary>The per-aircraft memos, for tests and the decision log.</summary>
    public IReadOnlyDictionary<string, AiAircraftMemo> Memos => _memos.ByCallsign;

    public void Tick(AiTickContext context)
    {
        _memos.KeepPresent(context);
        _memos.SettleOutcomes(context);

        var scope = new AiRuleScope
        {
            Tick = context,
            Position = Position,
            Jurisdiction = context.View.Jurisdiction(Position),
            Memos = _memos.ByCallsign,
            Pacing = _memos.Pacing,
            Desk = _memos.Desk,
        };
        foreach (IDecisionRule rule in _watchdogs)
        {
            context.CurrentRule = rule.Name;
            rule.Evaluate(scope);
        }

        context.CurrentRule = _approveCrossing.Name;
        _approveCrossing.Evaluate(scope);
        context.CurrentRule = _handToDeparture.Name;
        _handToDeparture.Evaluate(scope);
    }

    public void Reset()
    {
        _memos.Clear();
        _handToDeparture.Reset();
    }
}
