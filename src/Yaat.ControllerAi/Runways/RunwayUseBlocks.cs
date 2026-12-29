using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>
/// What each other aircraft keeps a departure waiting for by its use of the runway: one block at most, for the first use that applies. Use
/// from the other end comes first, then lining up or having landed, then being a departure ahead, then the rest. A use that makes no
/// block still hides the ones after it.
/// </summary>
internal static class RunwayUseBlocks
{
    /// <summary>The blocks, in no particular order. The departure's own surface row makes none.</summary>
    /// <param name="question">The departure, its runway and the traffic.</param>
    /// <returns>The blocks.</returns>
    public static IEnumerable<GateBlock> Of(TakeoffQuestion question)
    {
        var leaders = question.Leaders.ToDictionary(leader => leader.AircraftId, StringComparer.Ordinal);
        var surface = question.Runway.Surface.ToDictionary(use => use.AircraftId, StringComparer.Ordinal);
        surface.Remove(question.Departure.AircraftId);
        return leaders
            .Keys.Union(surface.Keys, StringComparer.Ordinal)
            .Select(id => BlockBy(leaders.GetValueOrDefault(id), surface.GetValueOrDefault(id), question))
            .OfType<GateBlock>();
    }

    private static GateBlock? BlockBy(LeaderRow? leader, SurfaceUse? use, TakeoffQuestion question)
    {
        if ((leader is not null) && (OppositeDirection.BlockBy(leader, JudgedOperation.Takeoff, question.NowSeconds) is { } opposite))
        {
            return opposite;
        }

        bool comesFirst = use?.Kind is SurfaceUseKind.LiningUp or SurfaceUseKind.LanderOnPavement or SurfaceUseKind.LanderOffPavement;
        if (!comesFirst && (leader is { Ahead: { } ahead }))
        {
            return DepartureSpacing.BlockBehind(leader.AircraftId, ahead, question.Departure, question.NowSeconds);
        }

        return use is null ? null : SurfaceBlocks.BlockBy(use, question.Departure, question.NowSeconds);
    }
}
