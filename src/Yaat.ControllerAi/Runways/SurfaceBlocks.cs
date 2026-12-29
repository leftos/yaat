using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Runways;

/// <summary>
/// What an aircraft on the surface of the runway keeps a departure waiting for (7110.65 3-1-3, 3-9-5, 3-9-6.a and .b). All of it waits on
/// an event, but for a lander whose clear time is known.
/// </summary>
public static class SurfaceBlocks
{
    /// <summary>The paragraph for an aircraft on the runway or not clear of it.</summary>
    private const string OccupiedRule = "3-9-6.b";

    /// <summary>The block <paramref name="use"/> makes, or null when the departure can be cleared behind it.</summary>
    /// <param name="use">The other aircraft's use of the runway.</param>
    /// <param name="departure">The judged departure.</param>
    /// <param name="nowSeconds">The time now, on the host's clock.</param>
    /// <returns>The block, or null.</returns>
    public static GateBlock? BlockBy(SurfaceUse use, DepartureRow departure, double nowSeconds) =>
        use.Kind switch
        {
            SurfaceUseKind.LiningUp => new GateBlock(GateBlockKind.LineUpOperation, use.AircraftId, "3-9-6.a", null),
            SurfaceUseKind.LanderOnPavement => LanderBlock(use, GateBlockKind.RunwayOccupied, departure, nowSeconds),
            SurfaceUseKind.LanderOffPavement => LanderBlock(use, GateBlockKind.RunwayFouled, departure, nowSeconds),
            SurfaceUseKind.OnSurface => new GateBlock(GateBlockKind.RunwayOccupied, use.AircraftId, OccupiedRule, null),
            SurfaceUseKind.Fouling => new GateBlock(GateBlockKind.RunwayFouled, use.AircraftId, OccupiedRule, null),
            SurfaceUseKind.Crossing => CrossingBlock(use.AircraftId),
            _ => throw new ArgumentOutOfRangeException(nameof(use), use.Kind, "Not a defined SurfaceUseKind value"),
        };

    /// <summary>The block of an aircraft that crosses the runway, or whose crossing claims it before it is there.</summary>
    /// <param name="aircraftId">The aircraft.</param>
    /// <returns>The block.</returns>
    internal static GateBlock CrossingBlock(string aircraftId) => new(GateBlockKind.CrossingInProgress, aircraftId, "3-1-3", null);

    /// <summary>
    /// The block a lander makes, or null when a departure at the hold short can be cleared behind it: turning off, and clear
    /// <see cref="TakeoffTiming.PrecedingTrafficSpareSeconds"/> before the earliest roll start. A departure in position waits until it is
    /// clear. The opening time is null when no clear time is known.
    /// </summary>
    private static GateBlock? LanderBlock(SurfaceUse lander, GateBlockKind kind, DepartureRow departure, double nowSeconds)
    {
        double? waitSeconds = departure.InPosition ? lander.ClearSeconds : WaitAtTheHoldShort(lander.ClearSeconds);
        if (!departure.InPosition && lander.TurningOff && (waitSeconds <= 0))
        {
            return null;
        }

        return new GateBlock(kind, lander.AircraftId, OccupiedRule, nowSeconds + waitSeconds);
    }

    private static double? WaitAtTheHoldShort(double? clearSeconds) =>
        (clearSeconds + TakeoffTiming.PrecedingTrafficSpareSeconds - TakeoffTiming.EarliestRollStartSeconds(inPosition: false)) is { } wait
            ? Math.Max(0, wait)
            : null;
}
