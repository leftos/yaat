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
    private readonly Dictionary<string, AiAircraftMemo> _memos = new(StringComparer.Ordinal);
    private readonly AiPacing _pacing = new();

    public AiPositionConfig Position { get; } = position;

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

        SettleOutcomes(context);

        var scope = new AiRuleScope
        {
            Tick = context,
            Position = Position,
            Jurisdiction = context.View.Jurisdiction(Position),
            Memos = _memos,
            Pacing = _pacing,
        };
        foreach (IDecisionRule rule in _watchdogs)
        {
            rule.Evaluate(scope);
        }

        _approveCrossing.Evaluate(scope);
        _handToDeparture.Evaluate(scope);
    }

    public void Reset()
    {
        _memos.Clear();
        _pacing.Reset();
        _handToDeparture.Reset();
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
