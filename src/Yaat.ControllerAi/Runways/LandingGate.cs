using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>Whether an arrival may be cleared to land to a full stop now, with all that is judged for the answer.</summary>
public sealed record LandingQuestion
{
    /// <summary>The time now, on the host's clock.</summary>
    public required double NowSeconds { get; init; }

    /// <summary>Seconds from a clearance to the pilot acting on it: readback and reaction.</summary>
    public required double LagSeconds { get; init; }

    /// <summary>The arrival. It is in none of the lists.</summary>
    public required LandingRow Follower { get; init; }

    /// <summary>The runway end it lands on, as normalised by the host.</summary>
    public required string RunwayEnd { get; init; }

    /// <summary>
    /// The departures and the other arrivals in the arrival's direction, and the aircraft in position, sorted by
    /// <see cref="LandingLeader.AircraftId"/>, ordinal, each once and none of them in <see cref="Surface"/>.
    /// </summary>
    public required IReadOnlyList<LandingLeader> Ahead { get; init; }

    /// <summary>The other aircraft on the runway's surface, sorted by <see cref="SurfaceUse.AircraftId"/>, ordinal, each once.</summary>
    public required IReadOnlyList<SurfaceUse> Surface { get; init; }

    /// <summary>
    /// The aircraft whose crossing claims the runway (<see cref="Yaat.ControllerAi.Coordination.RunwayClaims.Of"/>), sorted ordinal, each
    /// once.
    /// </summary>
    public required IReadOnlyList<string> CrossingClaimants { get; init; }

    /// <summary>
    /// The aircraft that use the runway or a parallel from the other end, or have departed from there, sorted by
    /// <see cref="LeaderRow.AircraftId"/>, ordinal, each once. What the rows say of the judged departure is said of the arrival, its wake
    /// turbulence category included; their spacing as a departure ahead is not read.
    /// </summary>
    public required IReadOnlyList<LeaderRow> Opposite { get; init; }
}

/// <summary>
/// Whether an arrival may be cleared to land to a full stop now, with separation that will exist when it reaches the landing threshold
/// (7110.65 3-10-3, 3-10-5, 3-10-6), with every reason it may not and when each ends. It judges the departures, landers and arrivals ahead
/// on its runway, each one and not the nearest alone, aircraft in position, anything else on the surface, crossings that claim it, and
/// traffic from the other end with its wake turbulence. It says nothing of an option, a touch-and-go or a low approach, nor of traffic on
/// runways that cross.
/// </summary>
public static class LandingGate
{
    /// <summary>Every reason the arrival may not be cleared to land now; none when it may.</summary>
    /// <param name="question">The arrival, its runway and the time.</param>
    /// <returns>
    /// The gate's answer, naming each aircraft that closes it, or those it is open on. An open one has no closing time: waiting does not
    /// close it by itself.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The question is unsound, as <see cref="PictureCheck.Check(LandingQuestion)"/> says.
    /// </exception>
    public static GateResult Judge(LandingQuestion question)
    {
        PictureCheck.Check(question);
        List<LandingAnswer> traffic =
        [
            .. question.Ahead.Select(leader => LandingTraffic.Behind(leader, question)).OfType<LandingAnswer>(),
            .. question.Surface.Select(use => LandingTraffic.Behind(use, question)),
        ];
        IEnumerable<GateBlock> byOthers =
        [
            .. traffic.Select(answer => answer.Block).OfType<GateBlock>(),
            .. question.CrossingClaimants.Select(SurfaceBlocks.CrossingBlock),
            .. question.Opposite.Select(row => OppositeDirection.BlockBy(row, JudgedOperation.Landing, question.NowSeconds)).OfType<GateBlock>(),
        ];
        List<GateBlock> blocks = [.. OwnBlocks(question.Follower), .. GateBlock.OnePerAircraft(byOthers)];
        return blocks.Count > 0
            ? new GateResult(blocks, null)
            : new GateResult([], null)
            {
                TrafficToTell =
                [
                    .. traffic
                        .OrderBy(answer => answer.GoneSeconds)
                        .ThenBy(answer => answer.AircraftId, StringComparer.Ordinal)
                        .Select(answer => answer.AircraftId),
                ],
            };
    }

    private static IEnumerable<GateBlock> OwnBlocks(LandingRow follower)
    {
        if ((follower.SecondsToThreshold is null) || (follower.DistanceNm is null))
        {
            yield return new GateBlock(GateBlockKind.Arrival, null, LandingTraffic.LandingRule, null);
        }
    }
}
