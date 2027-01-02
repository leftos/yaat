using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;

namespace Yaat.ControllerAi.Rules;

/// <summary>What Ground did about one crossing.</summary>
/// <param name="Issued">The clearance it gave; null when it gave none.</param>
/// <param name="Said">The request it made of the tower; null when it made none.</param>
/// <param name="Overdue">The request that is past its timeout; null when none is.</param>
internal sealed record CrossingServed(IssuedInstruction? Issued, CoordinationSaid? Said, Finding.CoordinationTimeout? Overdue)
{
    /// <summary>Nothing was done, and nothing is wrong.</summary>
    public static readonly CrossingServed Nothing = new(null, null, null);
}

/// <summary>
/// Ground rule: each runway a taxi route crosses needs the tower's approval (7110.65 §3-1-3.a). While nobody works the tower, Ground
/// works the runway too and clears the crossing itself once it is safe (<see cref="CrossingSafety"/>). While somebody does, Ground asks
/// for each crossing of a runway that is not known to be inactive, and clears it once it is approved and still safe; an inactive one
/// it clears itself. A crossing already asked for stays with the tower, whatever the runway is now. The host ranks the crossings among
/// the position's other work, so the rule is run in parts: a pass over the position's aircraft, then each crossing when its turn comes.
/// </summary>
internal static class RunwayCrossing
{
    /// <summary>The rule's name. It feeds the think-time draw, so it never changes.</summary>
    public const string RuleName = "runway-crossing";

    /// <summary>How long a request may go without an approval; then it is overdue, and is made again.</summary>
    public const double CoordinationTimeoutSeconds = 120;

    /// <summary>What the gate leaves to say of the runway: a crossing it lets through has nothing in its way.</summary>
    private const string Traffic = "no traffic";

    /// <summary>
    /// Forgets the crossing of each aircraft that is no longer waiting for one, with its think time and its request to the tower.
    /// </summary>
    /// <param name="aircraftIds">The position's aircraft.</param>
    /// <param name="waitingToCross">Those with a crossing to be served.</param>
    /// <param name="desk">The position's desk.</param>
    /// <param name="ledger">The requests.</param>
    public static void BeginPass(IReadOnlyList<string> aircraftIds, IReadOnlySet<string> waitingToCross, Desk desk, CrossingLedger ledger)
    {
        var stillCrossing = new HashSet<string>(StringComparer.Ordinal);
        foreach (string aircraftId in aircraftIds)
        {
            AircraftMemory memory = desk.MemoryOf(aircraftId);
            bool coordinating = memory.Intent is AircraftIntent.CrossingRequested or AircraftIntent.CrossingIssued;
            if (waitingToCross.Contains(aircraftId))
            {
                if (coordinating)
                {
                    stillCrossing.Add(aircraftId);
                }

                continue;
            }

            desk.Forget(RuleName, aircraftId);
            if (coordinating)
            {
                memory.SetIntent(AircraftIntent.None);
                memory.CrossingBarNode = null;
            }
        }

        ledger.KeepRequests(desk.PositionId, stillCrossing);
    }

    /// <summary>
    /// Clears the crossing, asks the tower for it, or leaves it for a later tick. A clearance given for the bar, whoever approved it,
    /// is given until its effect deadline to show on the bar before anything is given or asked again.
    /// </summary>
    /// <param name="ask">The crossing.</param>
    /// <param name="desk">The desk of the position responsible for the aircraft.</param>
    /// <param name="ledger">The requests and their approvals; a new request and the use of an approval are written into it.</param>
    /// <param name="checks">The traffic.</param>
    /// <returns>What was done.</returns>
    /// <exception cref="InvalidOperationException">The tower is to be asked and the aircraft's field is not known.</exception>
    public static CrossingServed Serve(CrossingAsk ask, Desk desk, CrossingLedger ledger, ICrossingChecks checks)
    {
        if (!desk.CanAct(RuleName, ask.AircraftId))
        {
            return CrossingServed.Nothing;
        }

        if (IsLastDone(AircraftIntent.CrossingIssued, ask, desk) && (desk.NowSeconds <= desk.MemoryOf(ask.AircraftId).DeadlineSeconds))
        {
            return CrossingServed.Nothing;
        }

        if (ask.LocalStaffed && StaysWithLocal(ask, desk))
        {
            return ServeThroughLocal(ask, desk, ledger, checks);
        }

        string reason = ask.LocalStaffed
            ? $"runway {ask.RunwayEnd} inactive, Local not asked; clear"
            : $"combined position, runway {ask.RunwayEnd} clear";
        return IsSafe(ask, ledger, checks) ? new CrossingServed(TryClear(ask, desk, reason), null, null) : CrossingServed.Nothing;
    }

    /// <summary>
    /// A crossing that is the tower's to approve: with an approval and the crossing still safe, Ground clears it and the approval is
    /// used up; with an approval and the crossing no longer safe it waits; with none it asks.
    /// </summary>
    private static CrossingServed ServeThroughLocal(CrossingAsk ask, Desk desk, CrossingLedger ledger, ICrossingChecks checks)
    {
        if (ledger.ApprovalFor(ask.AircraftId, ask.BarNode) is null)
        {
            return AskLocal(ask, desk, ledger);
        }

        if (!IsSafe(ask, ledger, checks) || (TryClear(ask, desk, $"Local approved, runway {ask.RunwayEnd} clear") is not { } issued))
        {
            return CrossingServed.Nothing;
        }

        ledger.Use(ask.AircraftId, ask.BarNode);
        return new CrossingServed(issued, null, null);
    }

    /// <summary>
    /// The crossing is the tower's to approve: it has been asked for already, or its runway is not known to be inactive.
    /// </summary>
    private static bool StaysWithLocal(CrossingAsk ask, Desk desk) =>
        IsLastDone(AircraftIntent.CrossingRequested, ask, desk) || !ask.ActiveListKnown || ask.ActiveListNamesIt || ask.UsedAheadByAnother;

    private static IssuedInstruction? TryClear(CrossingAsk ask, Desk desk, string reason)
    {
        string detail = $"{reason} ({Traffic}); cross at {ask.CurrentTaxiway ?? "the bar"}";
        IssuedInstruction? issued = desk.TryGive(ask.AircraftId, new Instruction.Cross(ask.RunwayEnd), new Reason(RuleName, detail));
        if (issued is not null)
        {
            Remember(AircraftIntent.CrossingIssued, ask, desk);
        }

        return issued;
    }

    /// <summary>
    /// One request per bar; past the timeout it is overdue and is made again, once per timeout, so that Ground does not go silent. One
    /// the ledger no longer holds is made afresh.
    /// </summary>
    private static CrossingServed AskLocal(CrossingAsk ask, Desk desk, CrossingLedger ledger)
    {
        AircraftMemory memory = desk.MemoryOf(ask.AircraftId);
        Finding.CoordinationTimeout? overdue = null;
        if (IsLastDone(AircraftIntent.CrossingRequested, ask, desk) && ledger.IsRequested(ask.AircraftId, ask.BarNode))
        {
            if (desk.NowSeconds - memory.CrossingAskedAtSeconds < CoordinationTimeoutSeconds)
            {
                return CrossingServed.Nothing;
            }

            overdue = new Finding.CoordinationTimeout(desk.PositionId, ask.AircraftId, ask.RunwayEnd, memory.CrossingAskedAtSeconds);
        }

        if (!desk.TryTransmit(memory, ask.AircraftId, RuleName))
        {
            return new CrossingServed(null, null, overdue);
        }

        string at = ask.TaxiwayAtBar ?? ask.CurrentTaxiway ?? "the hold-short";
        ledger.Request(RequestOf(ask, at, desk));
        Remember(AircraftIntent.CrossingRequested, ask, desk);
        memory.CrossingAskedAtSeconds = desk.NowSeconds;
        return new CrossingServed(
            null,
            new CoordinationSaid(CoordinationStep.Requested, desk.PositionId, ask.AircraftId, ask.RunwayEnd, at),
            overdue
        );
    }

    private static CrossingRequest RequestOf(CrossingAsk ask, string at, Desk desk) =>
        new()
        {
            AircraftId = ask.AircraftId,
            BarNode = ask.BarNode,
            FieldId = ask.FieldId ?? throw new InvalidOperationException($"{ask.AircraftId} asks Local for a crossing at no known airport"),
            RunwayEndId = ask.RunwayEndId,
            RunwayEnd = ask.RunwayEnd,
            At = at,
            RequestedBy = desk.PositionId,
            RequestedAtSeconds = desk.NowSeconds,
        };

    private static bool IsSafe(CrossingAsk ask, CrossingLedger ledger, ICrossingChecks checks) =>
        CrossingSafety.IsSafe(checks.CheckOf(ask.AircraftId, ask.BarNode), ledger);

    /// <summary>The last thing done for the aircraft is this, and at this crossing.</summary>
    private static bool IsLastDone(AircraftIntent intent, CrossingAsk ask, Desk desk)
    {
        AircraftMemory memory = desk.MemoryOf(ask.AircraftId);
        return (memory.Intent == intent) && (memory.CrossingBarNode == ask.BarNode);
    }

    private static void Remember(AircraftIntent intent, CrossingAsk ask, Desk desk)
    {
        AircraftMemory memory = desk.MemoryOf(ask.AircraftId);
        memory.SetIntent(intent);
        memory.CrossingBarNode = ask.BarNode;
    }
}
