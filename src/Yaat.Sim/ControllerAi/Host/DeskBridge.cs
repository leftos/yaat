using Yaat.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;

namespace Yaat.Sim.ControllerAi.Host;

/// <summary>
/// The core's desk over one rule scope: the position's memos, pacing and command sink. What the rule said is marked on the
/// aircraft's memo as <paramref name="saidIntent"/>, and while the mark stands the rule may not act for it again.
/// </summary>
/// <param name="scope">The rule scope of the tick.</param>
/// <param name="rule">The rule's name, which its think time is drawn from.</param>
/// <param name="saidIntent">The memo intent that records the rule's instruction.</param>
internal sealed class DeskBridge(AiRuleScope scope, string rule, GroundIntent saidIntent) : IDesk
{
    public bool CanAct(string aircraftId) =>
        !scope.Memos.TryGetValue(aircraftId, out AiAircraftMemo? memo) || ((memo.Intent != saidIntent) && memo.CanAct(scope.Now));

    public void Notice(string aircraftId) => scope.MemoFor(AircraftOf(aircraftId)).Observe(rule, scope.Now);

    public void Forget(string aircraftId)
    {
        if (scope.Memos.TryGetValue(aircraftId, out AiAircraftMemo? memo))
        {
            memo.ForgetObservation(rule);
        }
    }

    public bool TryIssue(string aircraftId, Instruction instruction, Reason why)
    {
        AircraftState aircraft = AircraftOf(aircraftId);
        AiAircraftMemo memo = scope.MemoFor(aircraft);
        if (!scope.TryIssue(aircraft, memo, InstructionWords.For(instruction), new AiIntent(why.Rule, why.Detail)))
        {
            return false;
        }

        memo.Intent = saidIntent;
        return true;
    }

    private AircraftState AircraftOf(string aircraftId) =>
        scope.Tick.Snapshot.First(aircraft => string.Equals(aircraft.Callsign, aircraftId, StringComparison.Ordinal));
}
