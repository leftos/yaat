using Microsoft.Extensions.Logging;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Data.Airport;

/// <summary>
/// Whether a bare push's end lets the aircraft taxi out past its parked neighbours: the first turn onto the taxilane the
/// push ends on (the nearest straight taxi edge), in each of its two directions, is the slow turn the taxi navigator flies
/// (<see cref="PathPrimitiveBuilder.SlowTurn"/> on the main-gear radius), sampled every <see cref="SampleDeg"/>. A direction
/// clears when the aircraft's outline keeps every aircraft at its stand at the pair's floor
/// (<see cref="GroundOutlineSweep.FloorFt"/> of the pair's wingtip buffer, anchored to nothing) over the whole turn. The planner
/// prefers an end where some direction clears, and notes the first blocker when none does (<see cref="TugTaxiOutBlockedWarning"/>).
/// </summary>
internal static class TugTaxiOutCheck
{
    private static readonly ILogger Log = SimLog.CreateLogger("TugTaxiOutCheck");

    /// <summary>The step the turn is sampled at, degrees of sweep.</summary>
    internal const double SampleDeg = 5.0;

    /// <summary>
    /// The aircraft at its stand that blocks the taxi out from <paramref name="end"/>: null when the first turn onto the taxilane
    /// clears every one in at least one direction, or when there is no aircraft at its stand or no taxilane; else the first one
    /// met on the turn in the taxilane's own direction (its first node to its second).
    /// </summary>
    /// <param name="layout">The airport's ground layout.</param>
    /// <param name="end">Where the push ends.</param>
    /// <param name="footprint">The pushed aircraft's dimensions; they set its outline and turn radius.</param>
    /// <param name="neighbours">The planner's parked neighbours; those at their stands are judged.</param>
    /// <returns>The blocker, or null.</returns>
    internal static TugParkedNeighbour? FirstBlocker(
        AirportGroundLayout layout,
        PushbackPose end,
        AircraftFootprint footprint,
        IReadOnlyList<TugParkedNeighbour> neighbours
    )
    {
        List<TugParkedNeighbour> parked = [.. neighbours.Where(n => n.AtStand)];
        if ((parked.Count == 0) || (layout.FindNearestTaxiEdge(end.Position) is not { } lane))
        {
            return null;
        }

        double laneDeg = GeoMath.BearingTo(lane.Edge.Nodes[0].Position, lane.Edge.Nodes[1].Position);
        TugParkedNeighbour? first = null;
        double[] travelDegs = [laneDeg, (laneDeg + 180.0) % 360.0];
        foreach (double travelDeg in travelDegs)
        {
            TugParkedNeighbour? blocker = FirstInTurn(end, travelDeg, footprint, parked);
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.LogDebug(
                    "Taxi out from {Lat:F6},{Lon:F6} nose {NoseDeg:F0} onto {Lane} toward {TravelDeg:F0}: {Result}",
                    end.Position.Lat,
                    end.Position.Lon,
                    end.NoseTrueDeg,
                    lane.Edge.TaxiwayName,
                    travelDeg,
                    blocker is null ? "clears" : $"blocked by {blocker.Describe()}"
                );
            }

            if (blocker is null)
            {
                return null;
            }

            first ??= blocker;
        }

        return first;
    }

    /// <summary>
    /// The first aircraft at its stand the outline comes inside the pair's floor of over the turn from <paramref name="end"/> onto
    /// <paramref name="travelDeg"/>, the first callsign in <paramref name="parked"/>'s order when two are met at once; null when none.
    /// </summary>
    private static TugParkedNeighbour? FirstInTurn(PushbackPose end, double travelDeg, AircraftFootprint footprint, List<TugParkedNeighbour> parked)
    {
        double radiusFt = CategoryPerformance.MainGearTurnRadiusFt(footprint.Category, footprint.TypeCode);
        PathPrimitiveSlowTurn turn = PathPrimitiveBuilder.SlowTurn(
            end.Position.Lat,
            end.Position.Lon,
            end.NoseTrueDeg,
            travelDeg,
            radiusFt,
            CategoryPerformance.ArcSpeedForRadiusKts(footprint.Category, radiusFt),
            toNodeId: 0
        );
        var frame = new GroundOutlineFrame(end.Position);
        var moverSize = GroundOutlineSize.Of(footprint, towedNoseFirst: false);
        int steps = (int)Math.Ceiling(turn.SweepDeg / SampleDeg);
        for (int step = 0; step <= steps; step++)
        {
            (LatLon position, double headingDeg) = PathPrimitiveBuilder.PoseAtSweep(turn, Math.Min(step * SampleDeg, turn.SweepDeg));
            var outline = GroundOutline.At(frame.ToLocal(position), headingDeg, moverSize);
            if (parked.Find(n => IsInsideFloor(outline, moverSize, frame, n)) is { } blocker)
            {
                return blocker;
            }
        }

        return null;
    }

    /// <summary>Whether one pose of the turn comes inside the pair's floor of a neighbour's outline.</summary>
    private static bool IsInsideFloor(GroundOutline outline, GroundOutlineSize moverSize, GroundOutlineFrame frame, TugParkedNeighbour neighbour)
    {
        var neighbourSize = GroundOutlineSize.Of(neighbour.Footprint, towedNoseFirst: neighbour.TowedNoseFirst);
        double bufferFt = GroundOutlineSweep.PairWingtipBufferFt(moverSize.DesignGroup, neighbourSize.DesignGroup);
        double clearanceFt = GroundOutline.Clearance(
            outline,
            GroundOutline.At(frame.ToLocal(neighbour.Position), neighbour.TrueHeadingDeg, neighbourSize)
        );
        return clearanceFt < GroundOutlineSweep.FloorFt(bufferFt, bufferFt);
    }
}
