using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>
/// Whether a departure cleared now has its separation from the next arrival to the same runway in time (7110.65 3-10-3.a.2), judged from
/// the latest start of its roll.
/// </summary>
public static class ArrivalSpacing
{
    /// <summary>The paragraph an arrival block carries.</summary>
    private const string Rule = "3-10-3.a.2";

    /// <summary>The block an arrival makes. It has no opening time: it ends with the landing, which the arrival's own rollout then times.</summary>
    /// <param name="arrival">The arrival.</param>
    /// <returns>The block.</returns>
    public static GateBlock Block(ArrivalRow arrival) => new(GateBlockKind.Arrival, arrival.AircraftId, Rule, null);

    /// <summary>
    /// Seconds the clearance can still wait before <paramref name="arrival"/> closes the gate, negative when it is closed already: what is
    /// left of the arrival's time after the latest roll start, the time to the separation and
    /// <see cref="TakeoffTiming.NextArrivalSpareSeconds"/>, or less for a category III arrival where the runway has a cut-off distance
    /// (<see cref="TakeoffRunway.ArrivalCutoffNm"/>).
    /// </summary>
    /// <param name="arrival">The arrival.</param>
    /// <param name="question">The departure, its runway and the time.</param>
    /// <returns>
    /// The seconds; null, a closed gate, when the arrival's time or the departure's way to the runway is not known, or the departure never
    /// gets the separation.
    /// </returns>
    public static double? SpareSeconds(ArrivalRow arrival, TakeoffQuestion question)
    {
        if (
            (arrival is not { EarliestSeconds: { } arrivalSeconds, DistanceNm: { } distanceNm })
            || (LatestRollStart(question.Departure, question.LagSeconds) is not { } latestStart)
            || (question.Departure.SeparationAfterRoll.For(arrival.Category) is not { } separationSeconds)
        )
        {
            return null;
        }

        double spare = arrivalSeconds - latestStart - separationSeconds - TakeoffTiming.NextArrivalSpareSeconds;
        if ((arrival.Category != RunwayCategory.III) || (question.Runway.ArrivalCutoffNm is not { } cutoffNm))
        {
            return spare;
        }

        double secondsToCutoff = (distanceNm <= 0) ? 0 : arrivalSeconds * (distanceNm - cutoffNm) / distanceNm;
        return Math.Min(spare, secondsToCutoff - latestStart);
    }

    /// <summary>
    /// Seconds from the clearance to the latest start of the roll; null when the departure's way to the runway is not known. One still
    /// lining up can take as long as from the hold short, and one not at its bar yet has the taxi to it as well.
    /// </summary>
    /// <param name="departure">The departure.</param>
    /// <param name="lagSeconds">Seconds from the clearance to the pilot acting on it.</param>
    /// <returns>The seconds, or null.</returns>
    internal static double? LatestRollStart(DepartureRow departure, double lagSeconds)
    {
        bool established = departure.InPosition && !departure.LiningUp;
        return TakeoffTiming.LatestRollStartSeconds(established, lagSeconds) + departure.SecondsToBar;
    }
}
