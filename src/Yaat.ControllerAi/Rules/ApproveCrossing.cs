using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// Tower rule: Ground's runway-crossing requests are answered (7110.65 §3-1-3), field by field and earliest first at each. One is
/// approved once the think time from the request is over and the crossing is safe now (<see cref="CrossingSafety"/>), and otherwise left
/// open without a word. An approval Ground has not used is taken back when its crossing is no longer safe, and its request is judged
/// again with no new think time; that is looked at again after the approvals, since one can make an older one unsafe.
/// </summary>
internal static class ApproveCrossing
{
    /// <summary>The rule's name. It feeds the think-time draw, so it never changes.</summary>
    public const string RuleName = "approve-crossing";

    /// <summary>
    /// Answers the requests at the position's fields. Each crossing is checked when its turn comes, against the ledger as the answers
    /// before it left it.
    /// </summary>
    /// <param name="positionId">The tower position.</param>
    /// <param name="fieldIds">The fields it answers for, in the order it takes them.</param>
    /// <param name="nowSeconds">The time.</param>
    /// <param name="ledger">The requests; the answers are written into it.</param>
    /// <param name="checks">The traffic.</param>
    /// <returns>What the position says, in order.</returns>
    public static IReadOnlyList<CoordinationSaid> Evaluate(
        string positionId,
        IReadOnlyList<string> fieldIds,
        double nowSeconds,
        CrossingLedger ledger,
        ICrossingChecks checks
    )
    {
        List<CoordinationSaid> said = [.. WithdrawUnsafe(positionId, ledger, checks)];
        foreach (CrossingRequest open in fieldIds.SelectMany(ledger.OpenRequests))
        {
            bool thought = nowSeconds >= open.RequestedAtSeconds + Pacing.ThinkSeconds(open.AircraftId, RuleName);
            if (thought && checks.IsThere(open.AircraftId) && IsSafe(open, ledger, checks))
            {
                ledger.Approve(open.AircraftId, open.BarNode, positionId, nowSeconds);
                said.Add(Say(CoordinationStep.Approved, positionId, open));
            }
        }

        said.AddRange(WithdrawUnsafe(positionId, ledger, checks));
        return said;
    }

    private static List<CoordinationSaid> WithdrawUnsafe(string positionId, CrossingLedger ledger, ICrossingChecks checks)
    {
        List<CoordinationSaid> said = [];
        foreach (CrossingRequest approved in ledger.UnusedApprovalsBy(positionId))
        {
            if (checks.IsThere(approved.AircraftId) && !IsSafe(approved, ledger, checks))
            {
                ledger.WithdrawApproval(approved.AircraftId, approved.BarNode);
                said.Add(Say(CoordinationStep.Withdrawn, positionId, approved));
            }
        }

        return said;
    }

    private static bool IsSafe(CrossingRequest crossing, CrossingLedger ledger, ICrossingChecks checks) =>
        CrossingSafety.IsSafe(checks.CheckOf(crossing.AircraftId, crossing.BarNode), ledger);

    private static CoordinationSaid Say(CoordinationStep step, string positionId, CrossingRequest crossing) =>
        new(step, positionId, crossing.AircraftId, crossing.RunwayEnd, crossing.At);
}
