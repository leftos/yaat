using Yaat.ControllerAi.Rules;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Ground rule 5: a departure is transferred to the tower (<c>CT OAK_TWR</c>) once its last runway crossing is done, a cleared one
/// included (7110.65 §3-1-3, §2-1-17.a; AIM 4-3-14.a): shortly before its runway's hold-short bar while it taxies there, or
/// standing at that bar when the last crossing ends there. The pilot's "holding short, ready" call then goes to Local. Only while
/// someone works Local at the airport (<see cref="CabStaffing.LocalIsStaffed"/>): a combined cab transfers nothing. The core
/// decides it (<see cref="HandToLocal"/>) from the tick's picture (<see cref="AiRuleScope.Picture"/>) and gives the instruction at
/// the position's desk; the wording stays here. The transfer is served from the position's request queue
/// (<see cref="QueuedRequestKind.Transfer"/>).
/// </summary>
public sealed class HandToLocalRule : IQueueServingRule
{
    /// <summary>Along-route distance to the departure-runway bar at which the transfer is made (about forty seconds of taxi).</summary>
    public const double HandoffDistanceFt = HandToLocal.HandoffDistanceFt;

    /// <summary>How far before <see cref="HandoffDistanceFt"/> the think time starts.</summary>
    public const double TransferNoticeLeadFt = HandToLocal.NoticeFt;

    public string Name => HandToLocal.RuleName;

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.Transfer;

    public void BeginPass(AiRuleScope scope)
    {
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            LetSendAgain(scope, aircraft);
        }

        HandToLocal.BeginPass(scope.Picture, scope.Position.PositionId, scope.Desk);
    }

    /// <summary>
    /// Forgets the transfer that stands for a pilot who is back on this position's frequency, so it is made again after a think time. A
    /// pilot who has yet to get the transfer, still in flight, is no such pilot; one who has it switches at once.
    /// </summary>
    private void LetSendAgain(AiRuleScope scope, AircraftState aircraft)
    {
        if (
            scope.Desk.IsStanding(Name, aircraft.Callsign)
            && (scope.Desk.MemoryOf(aircraft.Callsign) is { InFlight: null } memory)
            && aircraft.IsOnFrequencyOf(scope.Position.Identity, scope.Tick.Scenario.StudentPosition)
        )
        {
            memory.ClearStanding(Name);
            scope.Desk.Forget(Name, aircraft.Callsign);
            scope.Desk.Notice(Name, aircraft.Callsign);
        }
    }

    /// <summary>
    /// The along-route distance to the departure-runway bar of an aircraft whose transfer to Local is due; null for any other.
    /// </summary>
    internal static double? TransferDistanceFt(AiRuleScope scope, AircraftState aircraft) =>
        HandToLocal.DueAtFt(scope.Picture, aircraft.Callsign, scope.Desk);

    public void Serve(AiRuleScope scope, QueuedRequest entry)
    {
        if (HandToLocal.Serve(scope.Picture, entry.Aircraft.Callsign, scope.Desk))
        {
            scope.Send(scope.Desk.IssuedThisTick[^1]);
        }
    }

    public void EndPass(AiRuleScope scope) { }
}
