using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>A runway a departure wants to take off from: who arrives to it and who uses its surface.</summary>
public sealed record TakeoffRunway
{
    /// <summary>The runway end in use, as normalised by the host.</summary>
    public required string End { get; init; }

    /// <summary>
    /// How far out a category III arrival must still be at the latest start of the departure's roll, where the airport has such a local rule;
    /// null elsewhere.
    /// </summary>
    public required double? ArrivalCutoffNm { get; init; }

    /// <summary>The arrivals to this end, sorted by <see cref="ArrivalRow.AircraftId"/>, ordinal, each once.</summary>
    public required IReadOnlyList<ArrivalRow> Arrivals { get; init; }

    /// <summary>
    /// The aircraft on the runway's surface whose use of it <see cref="TakeoffQuestion.UseBlocks"/> does not judge, sorted by
    /// <see cref="SurfaceUse.AircraftId"/>, ordinal, each once. A departure ahead and opposite-direction traffic never get a row here, even
    /// when they make no block.
    /// </summary>
    public required IReadOnlyList<SurfaceUse> Surface { get; init; }
}

/// <summary>Whether a departure may be cleared for takeoff now, with all that is judged for the answer.</summary>
public sealed record TakeoffQuestion
{
    /// <summary>The time now, on the host's clock.</summary>
    public required double NowSeconds { get; init; }

    /// <summary>Seconds from a clearance to the pilot acting on it: readback and reaction.</summary>
    public required double LagSeconds { get; init; }

    /// <summary>The departure.</summary>
    public required DepartureRow Departure { get; init; }

    /// <summary>Its runway.</summary>
    public required TakeoffRunway Runway { get; init; }

    /// <summary>
    /// The blocks the host found by use of the runway, by departures ahead and by traffic from the other end, sorted by
    /// <see cref="GateBlock.AircraftId"/>, ordinal, each aircraft once.
    /// </summary>
    public required IReadOnlyList<GateBlock> UseBlocks { get; init; }

    /// <summary>
    /// The blocks the host found by wake turbulence, sorted by <see cref="GateBlock.AircraftId"/>, ordinal, each aircraft once.
    /// </summary>
    public required IReadOnlyList<GateBlock> WakeBlocks { get; init; }
}

/// <summary>
/// Whether a departure may be cleared for takeoff now (7110.65 3-9-5, 3-9-6, 3-9-10), with every reason it may not and when each ends. It
/// judges the departure's release and taxi, the traffic on the surface of its runway, a lander about to be clear of it, and the next
/// arrivals to its own end, and takes in what the host found of departures ahead, wake turbulence and traffic from the other end.
/// </summary>
public static class TakeoffGate
{
    /// <summary>Every reason the departure may not be cleared for takeoff now; none when it may.</summary>
    /// <param name="question">The departure, its runway and the time.</param>
    /// <returns>The gate's answer, naming each aircraft that closes it. The departure itself never does.</returns>
    /// <exception cref="ArgumentException">
    /// A list is unsorted or repeats an aircraft, a block of the host names the departure, an aircraft is both on the surface and in a use
    /// block, or a number is not finite.
    /// </exception>
    public static GateResult Judge(TakeoffQuestion question)
    {
        PictureCheck.Check(question);
        List<GateBlock> byUse = [.. question.UseBlocks, .. SurfaceBlocksOf(question)];

        // An aircraft that closes the gate already, with no opening time, is not listed a second time as an arrival.
        var blockedWithNoEnd = byUse.Where(block => block.OpensAtSeconds is null).Select(block => block.AircraftId).ToHashSet(StringComparer.Ordinal);
        List<(ArrivalRow Arrival, double? Spare)> behind =
        [
            .. question
                .Runway.Arrivals.Where(arrival => !IsTheDeparture(arrival.AircraftId, question) && !blockedWithNoEnd.Contains(arrival.AircraftId))
                .Select(arrival => (arrival, ArrivalSpacing.SpareSeconds(arrival, question))),
        ];
        List<GateBlock> blocks =
        [
            .. OwnBlocks(question.Departure),
            .. byUse,
            .. question.WakeBlocks,
            .. behind.Where(next => next.Spare is not >= 0).Select(next => ArrivalSpacing.Block(next.Arrival)),
        ];
        return new GateResult(blocks, (blocks.Count == 0) ? question.NowSeconds + behind.Min(next => next.Spare) : null);
    }

    /// <summary>The reasons that lie in the departure itself. All wait on an event, so none has an opening time.</summary>
    private static IEnumerable<GateBlock> OwnBlocks(DepartureRow departure)
    {
        if (departure.HeldForRelease)
        {
            yield return new GateBlock(GateBlockKind.HeldForRelease, null, "4-3-4", null);
        }

        if (departure.SuperOrHeavyInMotion)
        {
            yield return new GateBlock(GateBlockKind.HeavyInMotion, null, "3-9-6.c", null);
        }

        if (departure.CrossingLeft)
        {
            yield return new GateBlock(GateBlockKind.CrossingUnmade, null, "3-9-10.d", null);
        }
    }

    private static IEnumerable<GateBlock> SurfaceBlocksOf(TakeoffQuestion question) =>
        question
            .Runway.Surface.Where(use => !IsTheDeparture(use.AircraftId, question))
            .Select(use => SurfaceBlocks.BlockBy(use, question.Departure, question.NowSeconds))
            .OfType<GateBlock>();

    private static bool IsTheDeparture(string aircraftId, TakeoffQuestion question) =>
        string.Equals(aircraftId, question.Departure.AircraftId, StringComparison.Ordinal);
}
