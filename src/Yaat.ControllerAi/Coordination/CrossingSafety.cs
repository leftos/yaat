using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Coordination;

/// <summary>
/// Whether an aircraft may cross a runway now (7110.65 §3-1-3). Ground asks it before a crossing it clears, and the tower before it
/// approves one and while its approval stands. An approval given or taken back changes the answer for the next crossing asked about.
/// </summary>
public static class CrossingSafety
{
    /// <summary>
    /// Whether the crossing is safe: <see cref="CrossingGate"/> is clear, no other aircraft holds a takeoff clearance for the runway that
    /// it can use, and the crossing does not free the crosser's own takeoff clearance onto a claimed runway. A landing clearance or a
    /// line-up-and-wait counts only through the gate.
    /// </summary>
    /// <param name="check">The crossing; null when there is none to make, which is not safe.</param>
    /// <param name="ledger">The approvals as they stand.</param>
    /// <returns>True when it is safe.</returns>
    /// <exception cref="ArgumentException">A list of the check is unsorted or repeats an aircraft, or a distance is not finite.</exception>
    public static bool IsSafe(CrossingCheck? check, CrossingLedger ledger)
    {
        if (check is null)
        {
            return false;
        }

        PictureCheck.Check(check);
        return !check.CrosserHeld
            && CrossingGate.Judge(check.Question, check.Runway).IsClear
            && !AnotherMayTakeOffFromIt(check)
            && !FreesATakeoffOntoAClaimedRunway(check, ledger);
    }

    private static bool AnotherMayTakeOffFromIt(CrossingCheck check) =>
        check.Holders.Any(holder => !IsTheCrosser(holder.AircraftId, check) && !CannotUseYet(holder, check));

    /// <summary>
    /// Whether something keeps the holder of a takeoff clearance from using it now: it is held for release, it waits on the crosser, a
    /// crossing of another runway is still ahead of it, or it is behind the crosser on the way to the crosser's bar. The last two are
    /// read off its taxi route, which no longer counts once it goes straight onto the runway.
    /// </summary>
    private static bool CannotUseYet(TakeoffHolder holder, CrossingCheck check) =>
        holder.HeldForRelease
        || holder.WaitsOnCrosser
        || (!holder.GoesStraightOnto && (holder.CrossingLeft || IsBehindTheCrosser(holder.ToCrossersBarFt, check)));

    /// <summary>
    /// Whether the crosser, once across, could take off with no further clearance onto a runway another aircraft's crossing claims
    /// (<see cref="RunwayClaims"/>).
    /// </summary>
    private static bool FreesATakeoffOntoAClaimedRunway(CrossingCheck check, CrossingLedger ledger) =>
        check.OtherRunways.Any(runway => !runway.CrosserHasAnotherCrossingFirst && IsClaimedAgainstTheCrosser(runway, check, ledger));

    /// <summary>
    /// Whether an aircraft other than the crosser claims the runway. One that waits on the crosser or is queued behind it does not
    /// count: each would wait for the other for ever. Nor does one stuck behind another at its own bar, or two opposing queues would
    /// lock each other the same way.
    /// </summary>
    private static bool IsClaimedAgainstTheCrosser(OtherTakeoffRunway runway, CrossingCheck check, CrossingLedger ledger)
    {
        IReadOnlySet<string> approved = RunwayClaims.ApprovedAcross(runway.Runway, ledger);
        return runway.Others.Any(other =>
            !IsTheCrosser(other.Claim.AircraftId, check)
            && RunwayClaims.Claims(other.Claim, approved)
            && !other.WaitsOnCrosser
            && !IsQueuedBehindTheCrosser(other, check)
            && !IsStuckBehindAnotherAtItsBar(other)
        );
    }

    /// <summary>
    /// The claimant is behind the crosser and passes the crosser's bar before its own bar of the runway. One that comes to the
    /// crosser's bar from the other side, across the runway first, is not queued behind it.
    /// </summary>
    private static bool IsQueuedBehindTheCrosser(Claimant claimant, CrossingCheck check) =>
        IsBehindTheCrosser(claimant.ToCrossersBarFt, check) && (claimant.ToCrossersBarFt < claimant.Claim.NextBarFt);

    /// <summary>
    /// The claimant has not come to its own bar of the runway yet, and another aircraft holds there uncleared ahead of it: it cannot
    /// reach the runway before that one goes. One at its bar, or past it, is stuck behind nobody.
    /// </summary>
    private static bool IsStuckBehindAnotherAtItsBar(Claimant claimant) =>
        (claimant.OwnBar is { ShortOfIt: true } bar)
        && (bar.ToItFt > 0)
        && bar.HeldBy.Any(holder => !string.Equals(holder, claimant.Claim.AircraftId, StringComparison.Ordinal));

    /// <summary>The crosser's bar is ahead of both, and the other has further to go to it; level with the crosser is not behind it.</summary>
    private static bool IsBehindTheCrosser(double? toCrossersBarFt, CrossingCheck check) => toCrossersBarFt > check.CrosserToBarFt;

    private static bool IsTheCrosser(string aircraftId, CrossingCheck check) =>
        string.Equals(aircraftId, check.Question.CrosserId, StringComparison.Ordinal);
}
