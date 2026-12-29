using System.Diagnostics.CodeAnalysis;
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
    public static bool IsSafe(CrossingCheck? check, CrossingLedger ledger) =>
        IsSafeButForClaims(check) && !FreesATakeoffOntoAClaimedRunway(check, ledger);

    /// <summary>
    /// Whether the crossing is safe but for who claims a runway the crosser could then take off from: everything <see cref="IsSafe"/>
    /// asks, except that.
    /// </summary>
    /// <param name="check">The crossing; null when there is none to make, which is not safe.</param>
    /// <returns>True when only a claim can stand in its way.</returns>
    /// <exception cref="ArgumentException">A list of the check is unsorted or repeats an aircraft, or a distance is not finite.</exception>
    internal static bool IsSafeButForClaims([NotNullWhen(true)] CrossingCheck? check)
    {
        if (check is null)
        {
            return false;
        }

        PictureCheck.Check(check);
        return !check.CrosserHeld && CrossingGate.Judge(check.Question, check.Runway).IsClear && !AnotherMayTakeOffFromIt(check);
    }

    /// <summary>
    /// Whether approving a newer crossing would keep a departure waiting: its runway is one the departure is freed onto by its own
    /// crossing, and its claim would count against the departure. Nothing is held back where the newer crosser has to go first, because
    /// the departure could not take off before it (<see cref="CannotGoBeforeTheCrosser"/>), or because an aircraft whose claim stands
    /// against the departure waits on it. Whether either crossing is safe now is not looked at. How long the newer one is held back is
    /// the tower's to bound (<see cref="Rules.ApproveCrossing"/>).
    /// </summary>
    /// <param name="departure">The departure's own crossing.</param>
    /// <param name="newer">The newer request.</param>
    /// <param name="newerCheck">The crossing that request is for.</param>
    /// <param name="ledger">The approvals as they stand.</param>
    /// <returns>True when the newer crossing would hold the departure up.</returns>
    internal static bool WouldHoldUp(CrossingCheck departure, CrossingRequest newer, CrossingCheck newerCheck, CrossingLedger ledger) =>
        !newerCheck.Holders.Any(holder => IsTheCrosser(holder.AircraftId, departure) && CannotGoBeforeTheCrosser(holder, newerCheck))
        && !IsClaimedByOneWaitingOn(departure, newerCheck, ledger)
        && departure.OtherRunways.Any(runway => IsFreedOnto(runway, newer) && runway.Others.Any(other => IsRequester(other, newer, departure)));

    private static bool IsFreedOnto(OtherTakeoffRunway runway, CrossingRequest newer) =>
        !runway.CrosserHasAnotherCrossingFirst
        && string.Equals(runway.Runway.FieldId, newer.FieldId, StringComparison.Ordinal)
        && RunwayClaims.IsEndOf(newer.RunwayEndId, runway.Runway);

    private static bool IsRequester(Claimant claimant, CrossingRequest newer, CrossingCheck departure) =>
        string.Equals(claimant.Claim.AircraftId, newer.AircraftId, StringComparison.Ordinal) && CountsAgainstTheCrosser(claimant, departure);

    /// <summary>Whether a claim that stands against the departure belongs to an aircraft that waits on the newer crosser.</summary>
    private static bool IsClaimedByOneWaitingOn(CrossingCheck departure, CrossingCheck newerCheck, CrossingLedger ledger) =>
        departure.OtherRunways.Any(runway =>
            !runway.CrosserHasAnotherCrossingFirst
            && Claiming(runway, departure, ledger).Any(id => newerCheck.WaitingOnCrosser.Contains(id, StringComparer.Ordinal))
        );

    /// <summary>The aircraft whose claim on the runway stands against the crosser.</summary>
    private static IEnumerable<string> Claiming(OtherTakeoffRunway runway, CrossingCheck check, CrossingLedger ledger)
    {
        IReadOnlySet<string> approved = RunwayClaims.ApprovedAcross(runway.Runway, ledger);
        return runway
            .Others.Where(other => RunwayClaims.Claims(other.Claim, approved) && CountsAgainstTheCrosser(other, check))
            .Select(other => other.Claim.AircraftId);
    }

    private static bool AnotherMayTakeOffFromIt(CrossingCheck check) =>
        check.Holders.Any(holder => !IsTheCrosser(holder.AircraftId, check) && !CannotUseYet(holder, check));

    /// <summary>
    /// Whether something keeps the holder of a takeoff clearance from using it now: it cannot go before the crosser, or a crossing of
    /// another runway is still ahead of it, read off its taxi route.
    /// </summary>
    private static bool CannotUseYet(TakeoffHolder holder, CrossingCheck check) =>
        CannotGoBeforeTheCrosser(holder, check) || (!holder.GoesStraightOnto && holder.CrossingLeft);

    /// <summary>
    /// Whether the holder of a takeoff clearance cannot take off before the crosser has gone: it is held for release, it waits on the
    /// crosser, or it is behind the crosser on the way to the crosser's bar. The last is read off its taxi route, which no longer counts
    /// once it goes straight onto the runway.
    /// </summary>
    private static bool CannotGoBeforeTheCrosser(TakeoffHolder holder, CrossingCheck check) =>
        holder.HeldForRelease || holder.WaitsOnCrosser || (!holder.GoesStraightOnto && IsBehindTheCrosser(holder.ToCrossersBarFt, check));

    /// <summary>
    /// Whether the crosser, once across, could take off with no further clearance onto a runway another aircraft's crossing claims
    /// (<see cref="RunwayClaims"/>).
    /// </summary>
    private static bool FreesATakeoffOntoAClaimedRunway(CrossingCheck check, CrossingLedger ledger) =>
        check.OtherRunways.Any(runway => !runway.CrosserHasAnotherCrossingFirst && Claiming(runway, check, ledger).Any());

    /// <summary>
    /// Whether another aircraft's claim on a runway stands against the crosser. One that waits on the crosser or is queued behind it does
    /// not count: each would wait for the other for ever. Nor does one stuck behind another at its own bar, or two opposing queues would
    /// lock each other the same way.
    /// </summary>
    private static bool CountsAgainstTheCrosser(Claimant claimant, CrossingCheck check) =>
        !IsTheCrosser(claimant.Claim.AircraftId, check)
        && !claimant.WaitsOnCrosser
        && !IsQueuedBehindTheCrosser(claimant, check)
        && !IsStuckBehindAnotherAtItsBar(claimant);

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
