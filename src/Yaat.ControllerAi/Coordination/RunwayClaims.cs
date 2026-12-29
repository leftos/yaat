using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Coordination;

/// <summary>
/// Which runway crossings claim a runway before anyone is on it. A crossing claims it by an approval between positions, or by what the
/// aircraft does itself, so a crossing a person clears counts too, from the moment it is issued.
/// </summary>
public static class RunwayClaims
{
    /// <summary>How far before its bar a crossing is given, and a cleared one claims the runway.</summary>
    public const double PreClearDistanceFt = 500;

    /// <summary>
    /// The aircraft whose crossing claims the runway: approved to cross it, crossing it, or cleared across a bar it holds at or has
    /// within <see cref="PreClearDistanceFt"/>, the pilot's reaction included.
    /// </summary>
    /// <param name="runway">The runway.</param>
    /// <param name="aircraft">Every aircraft there is, sorted by id, ordinal, each once.</param>
    /// <param name="ledger">The approvals.</param>
    /// <returns>Their ids, in the order given.</returns>
    /// <exception cref="ArgumentException">The aircraft are unsorted or repeat one, or a distance is not finite.</exception>
    public static IReadOnlyList<string> Of(ClaimRunway runway, IReadOnlyList<ClaimRow> aircraft, CrossingLedger ledger)
    {
        PictureCheck.Check(aircraft);
        IReadOnlySet<string> approved = ApprovedAcross(runway, ledger);
        return [.. aircraft.Where(row => Claims(row, approved)).Select(row => row.AircraftId)];
    }

    /// <summary>The aircraft approved to cross the runway, those whose approval is used included.</summary>
    /// <param name="runway">The runway.</param>
    /// <param name="ledger">The approvals.</param>
    /// <returns>Their ids.</returns>
    internal static IReadOnlySet<string> ApprovedAcross(ClaimRunway runway, CrossingLedger ledger) =>
        ledger
            .Approvals(runway.FieldId)
            .Where(crossing => IsEndOf(crossing.RunwayEndId, runway))
            .Select(crossing => crossing.AircraftId)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>Whether the aircraft's crossing claims the runway; an approval does so wherever the aircraft is.</summary>
    /// <param name="aircraft">The aircraft.</param>
    /// <param name="approved">The aircraft approved to cross the runway.</param>
    /// <returns>True when it does.</returns>
    internal static bool Claims(ClaimRow aircraft, IReadOnlySet<string> approved) =>
        approved.Contains(aircraft.AircraftId) || (aircraft.OnGroundAtField && (ClaimsByWhatItDoes(aircraft) || ClaimsByWhatItWasTold(aircraft)));

    /// <summary>Whether the end is one of the runway's two.</summary>
    /// <param name="endId">The id of a runway end.</param>
    /// <param name="runway">The runway.</param>
    /// <returns>True when it is.</returns>
    internal static bool IsEndOf(string endId, ClaimRunway runway) =>
        string.Equals(endId, runway.End1Id, StringComparison.Ordinal) || string.Equals(endId, runway.End2Id, StringComparison.Ordinal);

    private static bool ClaimsByWhatItDoes(ClaimRow aircraft) =>
        aircraft.AcrossBy switch
        {
            AcrossBy.Crossing or AcrossBy.ReleasedAtItsBar => true,
            AcrossBy.Follow => IsNearOrUnmeasured(aircraft),
            AcrossBy.None => aircraft.ClearedBarFt <= PreClearDistanceFt,
            _ => throw new ArgumentOutOfRangeException(nameof(aircraft), aircraft.AcrossBy, "Not a defined AcrossBy value"),
        };

    private static bool ClaimsByWhatItWasTold(ClaimRow aircraft) =>
        aircraft.CrossBeingIssued && (aircraft.HeldAtCrossingBar || IsNearOrUnmeasured(aircraft));

    /// <summary>The bar is near, or there is none ahead to measure to: a follower between routes, a rollout or an exit claims at once.</summary>
    private static bool IsNearOrUnmeasured(ClaimRow aircraft) => (aircraft.NextBarFt is not { } ft) || (ft <= PreClearDistanceFt);
}
