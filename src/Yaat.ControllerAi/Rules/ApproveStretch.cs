using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// Tower rule: the requests for a taxiway stretch of its own are answered field by field, earliest first at each. One is approved once
/// the think time from the request is over and no departure is in the way, and is otherwise left open without a word. A request waits for
/// every older one for the same stretch, so a short think time never puts an aircraft ahead of one that asked before it. An approval
/// Ground has not used is taken back when a departure is in the way again, and its request is judged again with no new think time.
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
        List<StretchSaid> said = WithdrawUnsafe(positionId, ledger, checks);
        foreach (string fieldId in fieldIds)
        {
            foreach (StretchRequest open in ToApprove(ledger.OpenRequests(fieldId), nowSeconds, checks))
            {
                ledger.Approve(open.AircraftId, open.HoldNode, positionId, nowSeconds);
                said.Add(Say(CoordinationStep.Approved, positionId, open));
            }
        }

        return said;
    }

    private static List<StretchSaid> WithdrawUnsafe(string positionId, StretchLedger ledger, IStretchChecks checks)
    {
        List<StretchSaid> said = [];
        foreach (StretchRequest approved in ledger.UnusedApprovalsBy(positionId))
        {
            if (checks.IsThere(approved.AircraftId) && !IsSafe(approved, checks))
            {
                ledger.WithdrawApproval(approved.AircraftId, approved.HoldNode);
                said.Add(Say(CoordinationStep.Withdrawn, positionId, approved));
            }
        }

        return said;
    }

    /// <summary>For each stretch, its requests in order up to the first that has to wait.</summary>
    private static List<StretchRequest> ToApprove(IReadOnlyList<StretchRequest> open, double nowSeconds, IStretchChecks checks)
    {
        List<StretchRequest> approvable = [];
        var waitedFor = new HashSet<string>(StringComparer.Ordinal);
        foreach (StretchRequest request in open.Where(request => checks.IsThere(request.AircraftId)))
        {
            if (waitedFor.Contains(request.Stretch))
            {
                continue;
            }

            if (IsThoughtOver(request, nowSeconds) && IsSafe(request, checks))
            {
                approvable.Add(request);
            }
            else
            {
                waitedFor.Add(request.Stretch);
            }
        }

        return approvable;
    }

    private static bool IsThoughtOver(StretchRequest open, double nowSeconds) =>
        nowSeconds >= open.RequestedAtSeconds + Pacing.ThinkSeconds(open.AircraftId, RuleName);

    private static bool IsSafe(StretchRequest request, IStretchChecks checks) => checks.CheckOf(request.FieldId, request.Stretch).IsSafe;

    private static StretchSaid Say(CoordinationStep step, string positionId, StretchRequest request) =>
        new(step, positionId, request.AircraftId, request.Stretch);
}
