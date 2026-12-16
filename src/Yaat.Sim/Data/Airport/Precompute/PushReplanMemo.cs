namespace Yaat.Sim.Data.Airport.Precompute;

/// <summary>
/// The last replan <see cref="PushTargetLiveCheck"/> made for each push target, kept with what it was planned from: the
/// target is answered from it while nothing the planner read has changed, and planned again once anything has. One memo
/// serves one aircraft; it is not safe to share between threads.
/// </summary>
public sealed class PushReplanMemo
{
    /// <summary>
    /// How far from the aircraft another one still counts as an input of its replans, feet: longer than any tow off a stand
    /// plus both aircraft's reach, so one standing further off changes no plan.
    /// </summary>
    private const double KeyRangeFt = 3000.0;

    private readonly Dictionary<string, Replan> _byCommand = new(StringComparer.Ordinal);

    /// <summary>How many times a target was planned again, over every target.</summary>
    internal int ReplansMade { get; private set; }

    /// <summary>
    /// The remembered verdict on the target <paramref name="command"/> sends when it was planned from the same inputs as
    /// <paramref name="planned"/>; else the verdict <paramref name="replan"/> gives, remembered in its place.
    /// </summary>
    /// <param name="command">The target's command.</param>
    /// <param name="planned">The request the replan is made with.</param>
    /// <param name="replan">Plans the target again.</param>
    /// <returns>The verdict.</returns>
    internal PushTargetLiveVerdict VerdictFor(string command, TugRequest planned, Func<PushTargetLiveVerdict> replan)
    {
        if (_byCommand.TryGetValue(command, out Replan? last) && SameInputs(last.Planned, planned))
        {
            return last.Verdict;
        }

        PushTargetLiveVerdict verdict = replan();
        ReplansMade++;
        _byCommand[command] = new Replan(planned, verdict);
        return verdict;
    }

    /// <summary>
    /// Whether two requests for one target start from the same aircraft at the same pose and stand, with the same
    /// neighbours within <see cref="KeyRangeFt"/>. Every one of those counts, not only the one that blocked: another aircraft
    /// leaving may open a way past it.
    /// </summary>
    private static bool SameInputs(TugRequest a, TugRequest b) =>
        (a.Start == b.Start)
        && (a.StartsAtStand == b.StartsAtStand)
        && (a.StandName == b.StandName)
        && (a.Footprint == b.Footprint)
        && a.ParkedNeighbours.SequenceEqual(b.ParkedNeighbours)
        && DistantInRange(a).SequenceEqual(DistantInRange(b));

    private static IEnumerable<TugParkedNeighbour> DistantInRange(TugRequest request) =>
        request.DistantNeighbours.Where(n => (GeoMath.DistanceNm(request.Start.Position, n.Position) * GeoMath.FeetPerNm) <= KeyRangeFt);

    private sealed record Replan(TugRequest Planned, PushTargetLiveVerdict Verdict);
}
