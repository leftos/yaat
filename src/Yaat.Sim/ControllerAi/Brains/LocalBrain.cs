using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Rules;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;

namespace Yaat.Sim.ControllerAi.Brains;

/// <summary>
/// The AI Local position: runs the watchdog rules over its jurisdiction, unpaced, answers Ground's runway-crossing requests on
/// the interphone (<see cref="ApproveCrossingRule"/>, 7110.65 §3-1-3), lets aircraft through the taxiway stretches it lends Ground
/// (<see cref="ApproveStretch"/>), and hands each IFR departure off its
/// airport's runways to departure control about half a mile past the runway end (<see cref="HandToDepartureRule"/>,
/// 7110.65 §3-9-3.b.1), paced like a real frequency. Per-aircraft memos remember what was issued; last tick's outcomes
/// settle them before any rule runs. The watchdogs run first; then the core runs the other three rules in their order
/// (<see cref="LocalConductor"/>), and this class words and sends what they said. Last, an aircraft the position has given up on is
/// flagged (<see cref="GivenUpRule"/>).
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
    private readonly LocalConductor _conductor = new();
    private readonly HandToDepartureRule _handToDeparture = new();
    private readonly GivenUpRule _givenUp = new();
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

        Conduct(scope);

        context.CurrentRule = _givenUp.Name;
        _givenUp.Evaluate(scope);
    }

    public void Reset()
    {
        _memos.Clear();
        _handToDeparture.Reset();
    }

    private static void Show(AiRuleScope scope, TickCrossingChecks traffic, StretchSaid line) =>
        traffic.Find(line.AircraftId)?.PendingWarnings.Add(CoordinationWords.For(scope.Position.Callsign, line));

    private void Conduct(AiRuleScope scope)
    {
        AiTickContext context = scope.Tick;
        var checks = new TickCrossingChecks(context);
        int before = scope.Desk.IssuedThisTick.Count;
        var tick = new LocalTick(
            Position.PositionId,
            ApproveCrossingRule.FieldIdsOf(Position),
            scope.Now,
            context.Coordination.Ledger,
            checks,
            new LocalStretches(context.Coordination.Stretches, new TickStretchChecks(context), line => Show(scope, checks, line)),
            () => _handToDeparture.PictureFor(scope),
            rule => context.CurrentRule = rule
        );
        IReadOnlyList<CoordinationSaid> said = _conductor.Evaluate(tick, scope.Desk);

        context.CurrentRule = ApproveCrossing.RuleName;
        ApproveCrossingRule.Show(scope, checks, said);
        context.CurrentRule = _handToDeparture.Name;
        HandToDepartureRule.SendSince(scope, before);
    }
}
