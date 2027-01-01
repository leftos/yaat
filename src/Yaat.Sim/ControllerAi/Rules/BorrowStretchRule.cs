using Yaat.ControllerAi.Rules;
using Yaat.Sim.ControllerAi.Host;

namespace Yaat.Sim.ControllerAi.Rules;

/// <summary>
/// Ground rule: an aircraft held short of a taxiway stretch that belongs to Local while its runways depart (San Francisco's west end) is
/// released once Local lets it through. The core decides it (<see cref="BorrowStretch"/>). This class reads the hold for it
/// (<see cref="StretchRows.AskOf"/>) for each stretch in the position's request queue, passes over an aircraft a release would do more to
/// than clear its hold (<see cref="StretchRows.IsFreeToGo"/>), issues the release, puts the request on the aircraft's terminal and keeps
/// the <see cref="AiAnomalyKind.CoordinationTimeout"/> episode of one that goes unanswered. An AI Local answers on the coordination bus
/// (<see cref="AiCoordinationBus.Stretches"/>); a person on Local answers by releasing the aircraft. One left standing at a stretch that is
/// free again, at a hold Ground does not know as its own, is reported and not released (<see cref="ForgottenHolds"/>).
/// </summary>
public sealed class BorrowStretchRule : IQueueServingRule
{
    /// <summary>The aircraft whose request timed out on this pass.</summary>
    private readonly HashSet<string> _timedOut = new(StringComparer.Ordinal);

    public string Name => BorrowStretch.RuleName;

    public void Evaluate(AiRuleScope scope) => QueueServing.EvaluateAlone(this, scope);

    public bool Serves(QueuedRequestKind kind) => kind == QueuedRequestKind.Stretch;

    public void BeginPass(AiRuleScope scope)
    {
        _timedOut.Clear();
        foreach (AircraftState aircraft in scope.Jurisdiction)
        {
            scope.Memos.GetValueOrDefault(aircraft.Callsign)?.KeepStretchHold(aircraft);
        }

        BorrowStretch.BeginPass(
            [.. scope.Jurisdiction.Select(aircraft => aircraft.Callsign)],
            WaitingIn(scope).Select(aircraft => aircraft.Callsign).ToHashSet(StringComparer.Ordinal),
            scope.Desk,
            scope.Tick.Coordination.Stretches
        );
        ForgottenHolds.Report(scope);
    }

    public void Serve(AiRuleScope scope, QueuedRequest entry)
    {
        if (!StretchRows.IsFreeToGo(entry.Aircraft) || (StretchRows.AskOf(scope, entry.Aircraft) is not { } ask))
        {
            return;
        }

        StretchServed served = BorrowStretch.Serve(ask, scope.Desk, scope.Tick.Coordination.Stretches, new TickStretchChecks(scope.Tick));
        if (served.Issued is { } issued)
        {
            scope.Send(issued);
        }

        if (served.Said is { } said)
        {
            scope.MemoFor(entry.Aircraft).StretchHold = new StretchHold(ask.HoldNode, entry.Aircraft.Ground.AssignedTaxiRoute);
            entry.Aircraft.PendingWarnings.Add(CoordinationWords.For(scope.Position.Callsign, said));
        }

        if (served.Overdue is { } overdue)
        {
            _timedOut.Add(overdue.AircraftId);
            scope.Tick.Anomalies.Open(AiAnomalyKind.CoordinationTimeout, overdue.PositionId, overdue.AircraftId, scope.Now, overdue.Detail);
        }
    }

    /// <summary>Closes the episode of each aircraft that waits at a stretch and timed out on an earlier pass.</summary>
    public void EndPass(AiRuleScope scope)
    {
        foreach (AircraftState aircraft in WaitingIn(scope).Where(aircraft => !_timedOut.Contains(aircraft.Callsign)))
        {
            scope.Tick.Anomalies.Close(AiAnomalyKind.CoordinationTimeout, scope.Position.PositionId, aircraft.Callsign, scope.Now);
        }
    }

    /// <summary>The aircraft whose request the queue holds, in the jurisdiction's order.</summary>
    internal static IEnumerable<AircraftState> WaitingIn(AiRuleScope scope) =>
        scope.Jurisdiction.Where(aircraft => scope.GroundQueue.Holds(aircraft, QueuedRequestKind.Stretch));
}
