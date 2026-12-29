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
    /// The aircraft on the runway's surface, sorted by <see cref="SurfaceUse.AircraftId"/>, ordinal, each once. One that is also in
    /// <see cref="TakeoffQuestion.Leaders"/> closes the gate by one of its uses only.
    /// </summary>
    public required IReadOnlyList<SurfaceUse> Surface { get; init; }

    /// <summary>
    /// The aircraft whose crossing claims the runway (<see cref="Yaat.ControllerAi.Coordination.RunwayClaims.Of"/>), sorted ordinal, each
    /// once. The departure itself may be among them, and is not read. One that also closes the gate by its use of the runway is listed for
    /// whichever ends later.
    /// </summary>
    public IReadOnlyList<string> CrossingClaimants { get; init; } = [];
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
    /// The other aircraft that are, were or will be a departure, or use the runway from the other end, sorted by
    /// <see cref="LeaderRow.AircraftId"/>, ordinal, each once.
    /// </summary>
    public required IReadOnlyList<LeaderRow> Leaders { get; init; }

    /// <summary>
    /// The other aircraft that use a runway crossing the departure's path, sorted by <see cref="CrossingTrafficRow.AircraftId"/>, ordinal,
    /// each once.
    /// </summary>
    public IReadOnlyList<CrossingTrafficRow> Crossing { get; init; } = [];
}

/// <summary>
/// Whether a departure may be cleared for takeoff now (7110.65 3-9-5 to 3-9-8, 3-9-10, 3-10-4), with every reason it may not and when each
/// ends. It judges the departure's release and taxi, the traffic on the surface of its runway, a lander about to be clear of it,
/// crossings that claim it, the departures ahead and their wake turbulence, traffic from the other end, the next arrivals to its own end,
/// and the traffic on runways that cross its path.
/// </summary>
public static class TakeoffGate
{
    /// <summary>Every reason the departure may not be cleared for takeoff now; none when it may.</summary>
    /// <param name="question">The departure, its runway and the time.</param>
    /// <returns>The gate's answer, naming each aircraft that closes it. The departure itself never does.</returns>
    /// <exception cref="ArgumentException">
    /// A list is unsorted or repeats an aircraft, a leader or a row of crossing traffic is the departure itself, or a number is not finite.
    /// </exception>
    public static GateResult Judge(TakeoffQuestion question)
    {
        PictureCheck.Check(question);
        List<GateBlock> byUse = [.. RunwayUseBlocks.Of(question)];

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
            .. OnePerAircraft([.. byUse, .. ClaimBlocks(question), .. CrossingRunways.TrafficBlocks(question)]),
            .. CrossingRunways.WakeBlocks(question),
            .. question.Leaders.Select(leader => DepartureWake.BlockBehind(leader.Wake, question.NowSeconds)).OfType<GateBlock>(),
            .. behind.Where(next => next.Spare is not >= 0).Select(next => ArrivalSpacing.Block(next.Arrival)),
        ];
        double? leastSpare = new[] { behind.Min(next => next.Spare), CrossingRunways.LeastSpareSeconds(question) }.Min();
        return blocks.Count > 0
            ? new GateResult(blocks, null)
            : new GateResult([], question.NowSeconds + leastSpare) { TrafficToTell = [.. CrossingRunways.TrafficToTell(question)] };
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

    private static IEnumerable<GateBlock> ClaimBlocks(TakeoffQuestion question) =>
        question.Runway.CrossingClaimants.Where(id => !IsTheDeparture(id, question)).Select(SurfaceBlocks.CrossingBlock);

    /// <summary>Of each aircraft's blocks the one that ends last, and the first given of those that end together.</summary>
    private static IEnumerable<GateBlock> OnePerAircraft(IEnumerable<GateBlock> blocks) =>
        blocks.GroupBy(block => block.AircraftId, StringComparer.Ordinal).Select(ofOne => ofOne.Aggregate((held, next) => held.OrLaterEnding(next)));

    private static bool IsTheDeparture(string aircraftId, TakeoffQuestion question) =>
        string.Equals(aircraftId, question.Departure.AircraftId, StringComparison.Ordinal);
}
