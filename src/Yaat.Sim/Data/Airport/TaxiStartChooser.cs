using Microsoft.Extensions.Logging;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Picks the taxi start a route actually leaves: of the starts <see cref="AirportGroundLayout.TaxiStartCandidates"/> lists,
/// best first, the first one the caller's own resolution routes from. A fallback start beside a parked aircraft can be a
/// pocket every way out of which needs a reversal (YAAT-3899, SFO E3T's lead-in); the next fallback is tried instead. The TAXI
/// command, FOLLOWG's planner and the client's route preview all choose through here, so the preview shows the server's start.
/// </summary>
public static class TaxiStartChooser
{
    private static readonly ILogger Log = SimLog.CreateLogger("TaxiStartChooser");

    /// <summary>
    /// The first of <paramref name="candidates"/> whose <paramref name="tryResolve"/> reports no failure, with its result: a route,
    /// or an answer no other start could change; when every one routes nowhere, the first candidate with its result (the outcome a
    /// single pick gives, its refusal unchanged). Candidates past
    /// the one that routes are never enumerated. Each skipped candidate is logged at Debug as the next one is tried.
    /// </summary>
    /// <param name="candidates">The starts, best first.</param>
    /// <param name="nodeOf">The start node of a candidate, for the log.</param>
    /// <param name="tryResolve">
    /// The caller's resolution from a candidate: its result, and why it routes nowhere from that candidate (the next is tried), or
    /// null when the result stands.
    /// </param>
    /// <param name="callsign">The aircraft the start is for, for the log.</param>
    /// <returns>The chosen candidate and its result; null when there is no candidate.</returns>
    public static (TCandidate Candidate, TResult Result)? FirstRoutable<TCandidate, TResult>(
        IEnumerable<TCandidate> candidates,
        Func<TCandidate, GroundNode> nodeOf,
        Func<TCandidate, (TResult Result, string? Failure)> tryResolve,
        string? callsign
    )
    {
        (TCandidate Candidate, TResult Result)? first = null;
        (GroundNode Node, string Reason)? skipped = null;
        foreach (TCandidate candidate in candidates)
        {
            if (skipped is { } previous)
            {
                LogSkipped(callsign, previous, nodeOf(candidate));
            }

            (TResult result, string? failure) = tryResolve(candidate);
            if (failure is null)
            {
                return (candidate, result);
            }

            first ??= (candidate, result);
            skipped = (nodeOf(candidate), failure);
        }

        return first;
    }

    /// <summary>Logs at Debug that the start <paramref name="skipped"/> routes nowhere and <paramref name="next"/> is tried.</summary>
    private static void LogSkipped(string? callsign, (GroundNode Node, string Reason) skipped, GroundNode next) =>
        Log.TaxiStartStartNodeCannotReachThe(callsign, skipped.Node.Id, skipped.Reason, next.Id);
}

internal static partial class TaxiStartChooserLog
{
    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "[TaxiStart] {Callsign}: start node {Node} cannot reach the route ({Reason}); trying node {Next}"
    )]
    internal static partial void TaxiStartStartNodeCannotReachThe(this ILogger logger, string? callsign, int node, string reason, int next);
}
