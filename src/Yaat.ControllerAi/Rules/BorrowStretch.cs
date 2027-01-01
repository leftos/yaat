using System.Globalization;
using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;

namespace Yaat.ControllerAi.Rules;

/// <summary>What Ground did about one aircraft short of a borrowed stretch.</summary>
/// <param name="Issued">The release it gave; null when it gave none.</param>
/// <param name="Said">The request it made of the stretch's owner; null when it made none.</param>
/// <param name="Overdue">The request that is past its timeout; null when none is.</param>
internal sealed record StretchServed(IssuedInstruction? Issued, StretchSaid? Said, Finding.StretchTimeout? Overdue)
{
    /// <summary>Nothing was done, and nothing is wrong.</summary>
    public static readonly StretchServed Nothing = new(null, null, null);
}

/// <summary>
/// Ground rule: an aircraft held short of a taxiway stretch that belongs to the tower is released once the tower lets it through. Ground
/// asks when the aircraft comes within <see cref="RunwayClaims.PreClearDistanceFt"/> of the hold, asks again while no approval comes, and
/// judges the stretch once more just before the release. While nobody works the tower, Ground makes that judgement alone, and so it does,
/// without a question, once the stretch is not the tower's any more. The host ranks the aircraft among the position's other work, so the
/// rule is run in parts: a pass over the position's aircraft, then each one waiting at a stretch when its turn comes. The host serves only
/// one a release would do nothing else to (<see cref="IStretchChecks.IsFreeToGo"/>); the others keep what the rule remembers of them.
/// </summary>
internal static class BorrowStretch
{
    /// <summary>The rule's name. It feeds the think-time draw, so it never changes.</summary>
    public const string RuleName = "borrow-stretch";

    /// <summary>
    /// Forgets each aircraft that no longer waits at a stretch, with its think time, its release and its request, and puts back the request
    /// of one whose release was dropped.
    /// </summary>
    /// <param name="aircraftIds">The position's aircraft.</param>
    /// <param name="waiting">Those with an uncleared hold short of a borrowed stretch.</param>
    /// <param name="desk">The position's desk.</param>
    /// <param name="ledger">The requests.</param>
    public static void BeginPass(IReadOnlyList<string> aircraftIds, IReadOnlySet<string> waiting, Desk desk, StretchLedger ledger)
    {
        foreach (string aircraftId in aircraftIds.Where(id => !waiting.Contains(id)))
        {
            desk.Forget(RuleName, aircraftId);
            AircraftMemory memory = desk.MemoryOf(aircraftId);
            memory.ClearStanding(RuleName);
            memory.ReleasedHoldNode = null;
        }

        foreach (string aircraftId in aircraftIds.Where(waiting.Contains))
        {
            PutBackWhenDropped(aircraftId, desk.MemoryOf(aircraftId), ledger);
        }

        ledger.KeepRequests(desk.PositionId, aircraftIds.Where(waiting.Contains).ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>
    /// A release dropped before the pilot acted on it, because something had begun that it would have ended, used no approval: the request
    /// stands where it stood, and its owner judges it anew.
    /// </summary>
    private static void PutBackWhenDropped(string aircraftId, AircraftMemory memory, StretchLedger ledger)
    {
        if (memory is { IsLastDropped: true, ReleasedHoldNode: { } hold })
        {
            ledger.Reopen(aircraftId, hold);
            memory.ReleasedHoldNode = null;
        }
    }

    /// <summary>Releases the aircraft, asks for the stretch, or leaves it for a later tick.</summary>
    /// <param name="ask">The aircraft and its hold.</param>
    /// <param name="desk">The desk of the position responsible for the aircraft.</param>
    /// <param name="ledger">The requests and their approvals; a new request and the use of an approval are written into it.</param>
    /// <param name="checks">The traffic.</param>
    /// <returns>What was done.</returns>
    public static StretchServed Serve(StretchAsk ask, Desk desk, StretchLedger ledger, IStretchChecks checks)
    {
        if ((ask.DistanceFt > RunwayClaims.PreClearDistanceFt) || IsReleaseUnderWay(ask, desk))
        {
            return StretchServed.Nothing;
        }

        desk.MemoryOf(ask.AircraftId).ClearStanding(RuleName);
        if (!desk.CanAct(RuleName, ask.AircraftId))
        {
            return StretchServed.Nothing;
        }

        if (!ask.IsBorrowed)
        {
            return ReleaseIfSafe(ask, $"{ask.Stretch} no longer borrowed; resume taxi", desk, ledger, checks);
        }

        if (!ask.LocalStaffed)
        {
            return ReleaseIfSafe(ask, ClearedBy("combined position", ask), desk, ledger, checks);
        }

        return (ledger.ApprovalFor(ask.AircraftId, ask.HoldNode) is null)
            ? AskLocal(ask, desk, ledger)
            : ReleaseIfSafe(ask, ClearedBy("Local approved", ask), desk, ledger, checks);
    }

    /// <summary>A release was given at this very hold, nobody refused it, and it still has time to show there.</summary>
    private static bool IsReleaseUnderWay(StretchAsk ask, Desk desk)
    {
        AircraftMemory memory = desk.MemoryOf(ask.AircraftId);
        return memory.IsStanding(RuleName) && (memory.ReleasedHoldNode == ask.HoldNode) && (desk.NowSeconds <= memory.DeadlineSeconds);
    }

    private static string ClearedBy(string authority, StretchAsk ask) => $"{authority}, {ask.Stretch} clear of departures; resume taxi";

    private static StretchServed ReleaseIfSafe(StretchAsk ask, string why, Desk desk, StretchLedger ledger, IStretchChecks checks) =>
        checks.CheckOf(ask.FieldId, ask.Stretch).IsSafe ? Release(ask, why, desk, ledger) : StretchServed.Nothing;

    private static StretchServed Release(StretchAsk ask, string why, Desk desk, StretchLedger ledger)
    {
        if (desk.TryGive(ask.AircraftId, new Instruction.Resume(), new Reason(RuleName, why)) is not { } issued)
        {
            return StretchServed.Nothing;
        }

        AircraftMemory memory = desk.MemoryOf(ask.AircraftId);
        memory.MarkStanding(RuleName, issued.Number);
        memory.ReleasedHoldNode = ask.HoldNode;
        ledger.MarkReleased(ask.AircraftId, ask.HoldNode);
        return new StretchServed(issued, null, null);
    }

    /// <summary>
    /// One request per hold; past the timeout it is overdue and is made again, once per timeout, so that Ground does not go silent. One
    /// the ledger no longer holds, or whose release came to nothing, is made afresh.
    /// </summary>
    private static StretchServed AskLocal(StretchAsk ask, Desk desk, StretchLedger ledger)
    {
        Finding.StretchTimeout? overdue = null;
        if (ledger.RequestFor(ask.AircraftId, ask.HoldNode) is { IsReleased: false } standing)
        {
            if (desk.NowSeconds - standing.LastAskedAtSeconds < RunwayCrossing.CoordinationTimeoutSeconds)
            {
                return StretchServed.Nothing;
            }

            overdue = OverdueOf(standing);
        }

        if (!desk.TryTransmit(desk.MemoryOf(ask.AircraftId), ask.AircraftId, RuleName))
        {
            return new StretchServed(null, null, overdue);
        }

        ledger.Request(RequestOf(ask, desk));
        return new StretchServed(null, new StretchSaid(CoordinationStep.Requested, desk.PositionId, ask.AircraftId, ask.Stretch), overdue);
    }

    private static Finding.StretchTimeout OverdueOf(StretchRequest standing)
    {
        string detail = string.Create(
            CultureInfo.InvariantCulture,
            $"{standing.Stretch} requested at {standing.LastAskedAtSeconds:F0}s is still not approved"
        );
        return new Finding.StretchTimeout(standing.RequestedBy, standing.AircraftId, standing.LastAskedAtSeconds, detail);
    }

    private static StretchRequest RequestOf(StretchAsk ask, Desk desk) =>
        new()
        {
            AircraftId = ask.AircraftId,
            HoldNode = ask.HoldNode,
            FieldId = ask.FieldId,
            Stretch = ask.Stretch,
            RequestedBy = desk.PositionId,
            RequestedAtSeconds = desk.NowSeconds,
            LastAskedAtSeconds = desk.NowSeconds,
        };
}
