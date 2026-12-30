using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;

namespace Yaat.Sim;

/// <summary>Whether the closing check would stop an aircraft at a point ahead of it: passing a parked one, or lining up.</summary>
public static partial class GroundConflictDetector
{
    /// <summary>
    /// Whether the closing check (<see cref="ComputeClosingLimit"/>) would stop <paramref name="mover"/> for
    /// <paramref name="parked"/>, an aircraft at rest at its stand, once the mover is at <paramref name="position"/> heading
    /// <paramref name="headingDeg"/> on its assigned route.
    /// </summary>
    internal static bool WouldStopForParked(AircraftState mover, LatLon position, double headingDeg, AircraftState parked)
    {
        double distFt = GeoMath.DistanceNm(position, parked.Position) * FtPerNm;
        return IsStopped(new ClosingPair(mover, position, headingDeg, parked, MovementState.Stationary, distFt, RouteDriven: false));
    }

    /// <summary>
    /// Whether <paramref name="liningUp"/>, at <paramref name="pose"/> on its way onto
    /// <paramref name="runway"/>, is stopped there for <paramref name="waiting"/>, which stands lined up on it. Short of the pavement the one on
    /// the runway outranks it and the two need only be in conflict (<see cref="TryYieldByRank"/>); over it they are of one rank and the closing
    /// check decides (<see cref="ComputeClosingLimit"/>).
    /// </summary>
    internal static bool WouldStopLiningUp(
        AircraftState liningUp,
        (LatLon Position, double HeadingDeg) pose,
        RunwayInfo runway,
        AircraftState waiting
    )
    {
        double distFt = GeoMath.DistanceNm(pose.Position, waiting.Position) * FtPerNm;
        var pair = new ClosingPair(liningUp, pose.Position, pose.HeadingDeg, waiting, MovementState.Stationary, distFt, RouteDriven: true);
        return RunwayOccupancy.IsOverStrictPavement(pose.Position, runway) ? IsStopped(pair) : IsClosingConflict(pair);
    }

    /// <summary>Whether the closing check gives the pair's mover a limit of 0.</summary>
    private static bool IsStopped(ClosingPair pair) =>
        IsClosing(pair, diagnosticLog: null)
        && (ClosingSeparation(pair, diagnosticLog: null) is { } separation)
        && (TrailBandLimit(pair, separation, diagnosticLog: null) is { Limit: <= 0.0 });
}
