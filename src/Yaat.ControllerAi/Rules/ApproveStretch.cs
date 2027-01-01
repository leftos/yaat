using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// Tower rule: the requests for a taxiway stretch of its own are answered field by field, earliest first at each. One is approved once
/// the think time from the request is over and no departure is in the way, and is otherwise left open without a word. A request waits for
/// every older one for the same stretch, so a short think time never puts an aircraft ahead of one that asked before it, and until the
/// aircraft approved before it has been released. An approval Ground has not used is taken back when a departure is in the way again, and
/// its request is judged again with no new think time. It is taken back too when its aircraft cannot go
/// (<see cref="IStretchChecks.IsFreeToGo"/>): the request keeps its place, holds up no other, and is thought over anew from when the
/// aircraft is free, so that a stop that comes and goes is not answered each time.
/// </summary>
internal static class ApproveStretch
{
    /// <summary>The rule's name. It feeds the think-time draw, so it never changes.</summary>
    public const string RuleName = "approve-stretch";

    /// <summary>Answers the requests at the position's fields.</summary>
    /// <param name="positionId">The tower position.</param>
    /// <param name="fieldIds">The fields it answers for, in the order it takes them.</param>
    /// <param name="nowSeconds">The time.</param>
    /// <param name="ledger">The requests; the answers are written into it.</param>
    /// <param name="checks">The traffic.</param>
    /// <returns>What the position says, in order.</returns>
    public static IReadOnlyList<StretchSaid> Evaluate(
        string positionId,
        IReadOnlyList<string> fieldIds,
        double nowSeconds,
        StretchLedger ledger,
        IStretchChecks checks
    )
    {
        List<StretchSaid> said = WithdrawLapsed(positionId, ledger, checks);
        foreach (string fieldId in fieldIds)
        {
            foreach (StretchRequest open in ToApprove(fieldId, nowSeconds, ledger, checks))
            {
                ledger.Approve(open.AircraftId, open.HoldNode, positionId, nowSeconds);
                said.Add(Say(CoordinationStep.Approved, positionId, open));
            }
        }

        return said;
    }

    private static List<StretchSaid> WithdrawLapsed(string positionId, StretchLedger ledger, IStretchChecks checks)
    {
        List<StretchSaid> said = [];
        foreach (StretchRequest approved in ledger.UnusedApprovalsBy(positionId))
        {
            if (checks.IsThere(approved.AircraftId) && !(checks.IsFreeToGo(approved.AircraftId) && IsSafe(approved, checks)))
            {
                ledger.WithdrawApproval(approved.AircraftId, approved.HoldNode);
                said.Add(Say(CoordinationStep.Withdrawn, positionId, approved));
            }
        }

        return said;
    }

    /// <summary>
    /// For each stretch with no approval out, its oldest request of an aircraft that can go, when its time has come. One that cannot go
    /// is passed over, and the time is noted on its request.
    /// </summary>
    private static List<StretchRequest> ToApprove(string fieldId, double nowSeconds, StretchLedger ledger, IStretchChecks checks)
    {
        List<StretchRequest> approvable = [];
        var taken = new HashSet<string>(StringComparer.Ordinal);
        foreach (StretchRequest request in ledger.OpenRequests(fieldId).Where(request => checks.IsThere(request.AircraftId)))
        {
            if (!checks.IsFreeToGo(request.AircraftId))
            {
                ledger.MarkKept(request.AircraftId, request.HoldNode, nowSeconds);
                continue;
            }

            bool isNext = !ledger.IsApprovalOut(fieldId, request.Stretch) && taken.Add(request.Stretch);
            if (isNext && IsThoughtOver(request, nowSeconds) && IsSafe(request, checks))
            {
                approvable.Add(request);
            }
        }

        return approvable;
    }

    private static bool IsThoughtOver(StretchRequest open, double nowSeconds) =>
        nowSeconds >= (open.KeptAtSeconds ?? open.RequestedAtSeconds) + Pacing.ThinkSeconds(open.AircraftId, RuleName);

    private static bool IsSafe(StretchRequest request, IStretchChecks checks) => checks.CheckOf(request.FieldId, request.Stretch).IsSafe;

    private static StretchSaid Say(CoordinationStep step, string positionId, StretchRequest request) =>
        new(step, positionId, request.AircraftId, request.Stretch);
}
