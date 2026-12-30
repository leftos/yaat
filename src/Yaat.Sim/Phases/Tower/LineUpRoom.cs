using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Phases.Tower;

/// <summary>
/// Whether an aircraft gets onto a runway ahead of one that waits on it, for the simulated tower, which must know who can go first, and for the
/// pilot at the bar, who refuses a takeoff clearance when it cannot (<see cref="DepartureBarRefusal"/>).
/// </summary>
internal static class LineUpRoom
{
    /// <summary>
    /// The way of <paramref name="aircraft"/> onto the centreline of <paramref name="end"/> from the pose <paramref name="from"/>
    /// (<see cref="LineUpPath"/>); empty when none is known.
    /// </summary>
    public static IReadOnlyList<LatLon> WayOnto(
        AircraftState aircraft,
        RunwayInfo end,
        (LatLon Position, TrueHeading Heading) from,
        AirportGroundLayout? layout
    ) =>
        layout is null
            ? []
            : LineUpPath.Points(
                new LineUpPathInputs(
                    layout,
                    from.Position,
                    from.Heading,
                    end,
                    AircraftCategorization.Categorize(aircraft.AircraftType),
                    aircraft.AircraftType
                )
            );

    /// <summary>
    /// Whether <paramref name="liningUp"/> gets onto <paramref name="end"/> ahead of <paramref name="waiting"/>: its <paramref name="way"/> there
    /// ends farther on, and nowhere on it does the ground conflict detector stop it for the one waiting
    /// (<see cref="GroundConflictDetector.WouldStopLiningUp"/>).
    /// </summary>
    public static bool IsAheadOf(AircraftState liningUp, IReadOnlyList<LatLon> way, RunwayInfo end, AircraftState waiting) =>
        (GateTraffic.AlongFt(way[^1], end) > GateTraffic.AlongFt(waiting.Position, end))
        && !LineUpPath.Poses(way).Any(pose => GroundConflictDetector.WouldStopLiningUp(liningUp, pose, end, waiting));

    /// <summary>
    /// The same with no way known, from <paramref name="startFt"/>, the start of its roll: it needs half of each wingspan and
    /// <see cref="GroundOutlineSweep.WingtipBufferFt"/>, and <see cref="RollStart.LineUpAdvanceFt"/> for its turn, from the one waiting to there.
    /// </summary>
    public static bool IsAheadOf(AircraftState liningUp, double startFt, RunwayInfo end, AircraftState waiting)
    {
        double halfSpansFt =
            (AircraftFootprint.ResolveWingspanFt(liningUp.AircraftType) + AircraftFootprint.ResolveWingspanFt(waiting.AircraftType)) / 2;
        double roomFt = halfSpansFt + GroundOutlineSweep.WingtipBufferFt + RollStart.LineUpAdvanceFt;
        return startFt - GateTraffic.AlongFt(waiting.Position, end) >= roomFt;
    }
}
