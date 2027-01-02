using Yaat.ControllerAi.Rules;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Ground rule: a pilot who holds under a GIVEWAY, whoever gave it, and says that the traffic appears stopped is told to go on
/// (<c>RES</c>) or to stand by. The core decides it (<see cref="AnswerStoppedGiveWay"/>); the words and the sending stay here.
/// </summary>
public sealed class AnswerStoppedGiveWayRule : IQueueServingRule
{
    private readonly AnswerStoppedGiveWay _core = new();

    public string Name => AnswerStoppedGiveWay.RuleName;

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.StoppedGiveWay;

    /// <summary>Forgets the think time and the waits of every aircraft the rule does not answer; other rules' waits stay.</summary>
    public void BeginPass(AiRuleScope scope)
    {
        HashSet<string> answered = new(
            scope.Jurisdiction.Where(aircraft => Applies(aircraft, scope.Now)).Select(aircraft => aircraft.Callsign),
            StringComparer.Ordinal
        );
        _core.BeginPass(scope.Jurisdiction.Select(aircraft => aircraft.Callsign), answered, scope.Desk, scope.Waits.Core);
    }

    public void Serve(AiRuleScope scope, QueuedRequest entry)
    {
        AircraftState aircraft = entry.Aircraft;
        if (aircraft.PendingPilotRequest is not { } request)
        {
            return;
        }

        var ask = new TaxiAsk(aircraft, scope.MemoFor(aircraft), request, Name);
        StoppedGiveWayReply reply = _core.Serve(new TaxiAnswerHost(scope).TurnOf(ask));
        if (reply.Finding is { } finding)
        {
            TaxiChooser.OpenEndlessWait(scope, finding);
        }

        if (reply.Issued is { } issued)
        {
            scope.SendAnswer(ask, issued, (reply.Standby is { } standby) ? TaxiChooser.Said(scope, ask, standby) : null);
        }
    }

    public void EndPass(AiRuleScope scope) { }

    /// <summary>Forgets every wait: a snapshot restore resets the brain.</summary>
    public void Reset() => _core.Reset();

    /// <summary>The aircraft the rule acts on: still holding under the GIVEWAY whose traffic it reported stopped, its open call heard.</summary>
    public static bool Applies(AircraftState aircraft, double nowSeconds) =>
        aircraft.IsOnGround
        && aircraft.Ground.GiveWayStoppedTrafficReported
        && (aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.GiveWayStopped } request)
        && request.IsHeardBy(nowSeconds);
}
