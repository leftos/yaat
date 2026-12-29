using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>
/// Whether a departure cleared now is separated from the traffic on runways that cross its path: from an aircraft ahead there
/// (7110.65 3-9-8.b.1 and .b.2), from the next arrivals there (3-10-4.a) and from the wake turbulence left where the paths cross
/// (3-9-8.b.4).
/// </summary>
internal static class CrossingRunways
{
    private const string ArrivalRule = "3-10-4.a";
    private const string WakeRule = "3-9-8.b.4";

    /// <summary>The blocks by what the crossing traffic does there, one at most for each aircraft.</summary>
    /// <param name="question">The departure and the traffic.</param>
    /// <returns>The blocks, in the order of the rows.</returns>
    public static IEnumerable<GateBlock> TrafficBlocks(TakeoffQuestion question) =>
        question.Crossing.Select(row => TrafficBlock(row, question)).OfType<GateBlock>();

    /// <summary>The blocks by the wake turbulence of the crossing traffic, one at most for each aircraft.</summary>
    /// <param name="question">The departure and the traffic.</param>
    /// <returns>The blocks, in the order of the rows.</returns>
    public static IEnumerable<GateBlock> WakeBlocks(TakeoffQuestion question) =>
        question.Crossing.Where(row => !OnlyArrives(row)).Select(row => WakeBlock(row, question.NowSeconds)).OfType<GateBlock>();

    /// <summary>
    /// Seconds the clearance can still wait before the first of the crossing arrivals closes the gate; null when there is none. It holds
    /// for an open gate only: an arrival that closes it for want of a number is passed over.
    /// </summary>
    /// <param name="question">The departure and the traffic.</param>
    /// <returns>The seconds, or null.</returns>
    public static double? LeastSpareSeconds(TakeoffQuestion question) =>
        question.Crossing.Select(row => row.Arrival).OfType<CrossingArrival>().Min(arrival => SpareSeconds(arrival, question));

    /// <summary>The aircraft the departure is told about when it is cleared, and that are told about it (7110.65 3-9-8.a).</summary>
    /// <param name="question">The departure and the traffic.</param>
    /// <returns>The arrivals, those ahead that are not out of the way yet and those that hold nothing up, in the order of the rows.</returns>
    public static IEnumerable<string> TrafficToTell(TakeoffQuestion question) =>
        question
            .Crossing.Where(row => row.IsThere || (row.Arrival is not null) || (row.Ahead is { ReleasedInSeconds: null or > 0 }))
            .Select(row => row.AircraftId);

    /// <summary>
    /// The departure goes before one that only arrives, so the wake it will leave is never in the departure's way. A wake whose clock has
    /// started was left on an earlier pass, and is.
    /// </summary>
    private static bool OnlyArrives(CrossingTrafficRow row) => row is { Arrival: not null, Ahead: null, Wake.ClockStartedAtSeconds: null };

    /// <summary>The arrival's block comes first: it has no opening time, so it ends no earlier than the other.</summary>
    private static GateBlock? TrafficBlock(CrossingTrafficRow row, TakeoffQuestion question)
    {
        if ((row.Arrival is { } arrival) && (SpareSeconds(arrival, question) is not >= 0))
        {
            return new GateBlock(GateBlockKind.IntersectingRunway, row.AircraftId, ArrivalRule, null);
        }

        return row.Ahead is { } ahead ? AheadBlock(row.AircraftId, ahead, question) : null;
    }

    private static GateBlock? AheadBlock(string aircraftId, CrossingPreceding ahead, TakeoffQuestion question)
    {
        double? waitSeconds = ahead.ReleasedInSeconds - DepartureSpacing.NeededAtSeconds(question.Departure.InPosition);
        return waitSeconds <= 0
            ? null
            : new GateBlock(GateBlockKind.IntersectingRunway, aircraftId, RuleOf(ahead.Kind), question.NowSeconds + waitSeconds);
    }

    private static string RuleOf(CrossingPrecedingKind kind) =>
        kind switch
        {
            CrossingPrecedingKind.Departure => "3-9-8.b.1",
            CrossingPrecedingKind.Lander => "3-9-8.b.2",
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a defined CrossingPrecedingKind value"),
        };

    /// <summary>
    /// What is left of the arrival's time once the departure, rolling at the latest, is past the crossing with
    /// <see cref="TakeoffTiming.NextArrivalSpareSeconds"/> to spare, or of its way to the cut-off when that is less. Null, a closed gate,
    /// when a number is not known or the arrival is inside the cut-off.
    /// </summary>
    private static double? SpareSeconds(CrossingArrival arrival, TakeoffQuestion question)
    {
        if (
            (arrival is not { EarliestSeconds: { } earliest, ThresholdSeconds: { } toThreshold, ThresholdDistanceNm: { } distanceNm })
            || (arrival.PassAfterRollSeconds is not { } passSeconds)
            || (ArrivalSpacing.LatestRollStart(question.Departure, question.LagSeconds) is not { } latestStart)
        )
        {
            return null;
        }

        double spare = earliest - latestStart - passSeconds - TakeoffTiming.NextArrivalSpareSeconds;
        if (arrival.CutoffNm is not { } cutoffNm)
        {
            return spare;
        }

        return distanceNm < cutoffNm ? null : Math.Min(spare, SecondsToCutoff(toThreshold, distanceNm, cutoffNm));
    }

    /// <summary>The cut-off binds when the clearance is issued, not at the roll, so no part of the roll's delay is taken off.</summary>
    private static double SecondsToCutoff(double secondsToThreshold, double distanceNm, double cutoffNm) =>
        (distanceNm <= cutoffNm) ? 0 : secondsToThreshold * (distanceNm - cutoffNm) / distanceNm;

    /// <summary>The intervals are those of one runway; like them they run to the clearance (3-9-8.b.4 NOTE).</summary>
    private static GateBlock? WakeBlock(CrossingTrafficRow row, double nowSeconds)
    {
        if (
            (row.Wake is not { OnGroundAtCrossing: false } wake)
            || (WakeIntervals.BehindDeparture(wake.Category, wake.DepartureCategory, asOneRunway: true) is not { } interval)
        )
        {
            return null;
        }

        double? opensAt = wake.ClockStartedAtSeconds + interval.Seconds;
        return opensAt <= nowSeconds ? null : new GateBlock(GateBlockKind.Wake, row.AircraftId, WakeRule, opensAt);
    }
}
