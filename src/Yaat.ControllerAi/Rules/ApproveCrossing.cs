using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;

namespace Yaat.ControllerAi.Rules;

/// <summary>
/// Tower rule: Ground's runway-crossing requests are answered (7110.65 §3-1-3), field by field and earliest first at each. One is
/// approved once the think time from the request is over, the crossing is safe now (<see cref="CrossingSafety"/>) and it would not hold
/// up a departure that asked before it, and otherwise left open without a word. An approval Ground has not used is taken back when its
/// crossing is no longer safe, and its request is judged again with no new think time; that is looked at again after the approvals, since
/// one can make an older one unsafe.
/// <para>
/// The hold for an older departure is bounded, since a circle of waits can run through it that no request shows. Its time starts when
/// nothing but claims is in the departure's way and a newer request it would hold up has been thought over, and runs on while a gate
/// opens and shuts for either. Once it has run for <see cref="RunwayCrossing.CoordinationTimeoutSeconds"/>, the first pass that finds
/// such a newer crossing safe approves it, and the time starts again. So claims that together end within the bound never let it run
/// out, and the departure gets its turn; overlapping claims that outlast it let one newer request past, and never a second one before
/// the departure has held for another bound. While something else is in its way the departure holds nobody back. Once approved, it
/// holds newer requests back until its approval is used or withdrawn.
/// </para>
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
        Pass pass = new(nowSeconds, ledger, checks);
        foreach (CrossingRequest open in fieldIds.SelectMany(ledger.OpenRequests))
        {
            if (IsThoughtOver(open, nowSeconds) && (pass.CheckOf(open) is { } check) && MayBeApproved(open, check, pass))
            {
                EndHoldsOn(open, check, pass);
                ledger.Approve(open.AircraftId, open.BarNode, positionId, nowSeconds);
                said.Add(Say(CoordinationStep.Approved, positionId, open));
            }
        }

        said.AddRange(WithdrawUnsafe(positionId, ledger, checks));
        foreach (string fieldId in fieldIds)
        {
            TimeHolds(ledger.OpenRequests(fieldId), pass);
        }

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

    private static bool IsThoughtOver(CrossingRequest open, double nowSeconds) =>
        nowSeconds >= open.RequestedAtSeconds + Pacing.ThinkSeconds(open.AircraftId, RuleName);

    /// <summary>
    /// Whether the crossing is safe and no older departure it would hold up keeps it waiting (7110.65 §2-1-4, first come, first served):
    /// there is none, or every one has held for the whole bound.
    /// </summary>
    private static bool MayBeApproved(CrossingRequest open, CrossingCheck check, Pass pass) =>
        CrossingSafety.IsSafe(check, pass.Ledger)
        && DeparturesHeldUpBy(open, check, pass)
            .Where(departure => CrossingSafety.IsSafeButForClaims(pass.CheckOf(departure)))
            .All(departure => HasHeldForTheBound(departure, pass.NowSeconds));

    /// <summary>
    /// The departures that asked before, still wait for their crossing clearance and would be held up by this crossing, whether or not
    /// their own is safe now.
    /// </summary>
    private static IEnumerable<CrossingRequest> DeparturesHeldUpBy(CrossingRequest newer, CrossingCheck newerCheck, Pass pass) =>
        pass
            .Ledger.UnusedRequests(newer.FieldId)
            .TakeWhile(older => (older.AircraftId != newer.AircraftId) || (older.BarNode != newer.BarNode))
            .Where(older => (pass.CheckOf(older) is { } departure) && CrossingSafety.WouldHoldUp(departure, newer, newerCheck, pass.Ledger));

    private static bool HasHeldForTheBound(CrossingRequest departure, double nowSeconds) =>
        !departure.IsApproved
        && (departure.HoldingBackSinceSeconds is { } since)
        && (nowSeconds - since >= RunwayCrossing.CoordinationTimeoutSeconds);

    /// <summary>The departures that let this crossing past have to hold for another bound before the next one.</summary>
    private static void EndHoldsOn(CrossingRequest newer, CrossingCheck newerCheck, Pass pass)
    {
        foreach (CrossingRequest departure in DeparturesHeldUpBy(newer, newerCheck, pass))
        {
            pass.Ledger.HoldBackSince(departure.AircraftId, departure.BarNode, null);
        }
    }

    /// <summary>Starts the time of each departure that has begun to hold a newer request back, and ends it where none is left.</summary>
    /// <param name="open">The open requests of one field, in the ledger's order.</param>
    /// <param name="pass">The pass.</param>
    private static void TimeHolds(IReadOnlyList<CrossingRequest> open, Pass pass)
    {
        for (int i = 0; i < open.Count; i++)
        {
            CrossingRequest departure = open[i];
            if (pass.CheckOf(departure) is not { } check)
            {
                continue;
            }

            IEnumerable<CrossingRequest> newer = open.Skip(i + 1);
            if (departure.HoldingBackSinceSeconds is null)
            {
                if (StartsToHold(check, newer, pass))
                {
                    pass.Ledger.HoldBackSince(departure.AircraftId, departure.BarNode, pass.NowSeconds);
                }
            }
            else if (!HasOneLeftToHold(check, newer, pass))
            {
                pass.Ledger.HoldBackSince(departure.AircraftId, departure.BarNode, null);
            }
        }
    }

    private static bool StartsToHold(CrossingCheck departure, IEnumerable<CrossingRequest> newer, Pass pass) =>
        CrossingSafety.IsSafeButForClaims(departure)
        && newer.Any(request =>
            IsThoughtOver(request, pass.NowSeconds)
            && (pass.CheckOf(request) is { } check)
            && CrossingSafety.WouldHoldUp(departure, request, check, pass.Ledger)
        );

    /// <summary>
    /// Whether a newer request the departure would hold up is left, thought over or not and safe now or not. One with no crossing to
    /// judge in this pass counts as left: the ledger drops it once it is over.
    /// </summary>
    private static bool HasOneLeftToHold(CrossingCheck departure, IEnumerable<CrossingRequest> newer, Pass pass) =>
        newer.Any(request => (pass.CheckOf(request) is not { } check) || CrossingSafety.WouldHoldUp(departure, request, check, pass.Ledger));

    private static bool IsSafe(CrossingRequest crossing, CrossingLedger ledger, ICrossingChecks checks) =>
        CrossingSafety.IsSafe(checks.CheckOf(crossing.AircraftId, crossing.BarNode), ledger);

    private static CoordinationSaid Say(CoordinationStep step, string positionId, CrossingRequest crossing) =>
        new(step, positionId, crossing.AircraftId, crossing.RunwayEnd, crossing.At);

    /// <summary>One pass over the requests; the traffic stands still in it, so each crossing is looked up once.</summary>
    private sealed record Pass(double NowSeconds, CrossingLedger Ledger, ICrossingChecks Checks)
    {
        private readonly Dictionary<(string AircraftId, int BarNode), CrossingCheck?> _known = [];

        /// <summary>The request's crossing; null when its aircraft is not there or has no such crossing to make.</summary>
        public CrossingCheck? CheckOf(CrossingRequest request)
        {
            (string AircraftId, int BarNode) key = (request.AircraftId, request.BarNode);
            if (!_known.TryGetValue(key, out CrossingCheck? check))
            {
                check = Checks.IsThere(request.AircraftId) ? Checks.CheckOf(request.AircraftId, request.BarNode) : null;
                _known[key] = check;
            }

            return check;
        }
    }
}
