using Xunit;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Helpers;

/// <summary>
/// The RPO's way out of a ground standoff the detector leaves standing: the pair stops short of each other, the amber
/// wait-cycle line is said for them (<see cref="AircraftGroundOps.AnnouncedWaitCycle"/>), and the instructor removes one of
/// them as the <c>DEL</c> command does (<see cref="SimulationEngine.DeleteAircraft"/>), after which the rest of the session
/// goes on.
/// </summary>
internal static class StandoffBreak
{
    /// <summary>Whether <paramref name="a"/> and <paramref name="b"/> both carry the same announced wait cycle, one naming both.</summary>
    internal static bool IsAnnounced(SimulationEngine engine, string a, string b) =>
        (engine.FindAircraft(a)?.Ground.AnnouncedWaitCycle is { } signature)
        && string.Equals(engine.FindAircraft(b)?.Ground.AnnouncedWaitCycle, signature, StringComparison.Ordinal)
        && signature.Split(',').Contains(a, StringComparer.Ordinal)
        && signature.Split(',').Contains(b, StringComparer.Ordinal);

    /// <summary>The clearance between the two aircraft's outlines, feet; positive infinity when either is gone.</summary>
    internal static double ClearanceFt(SimulationEngine engine, string a, string b) =>
        (engine.FindAircraft(a) is { } first) && (engine.FindAircraft(b) is { } second)
            ? GroundOutline.ClearanceBetween(first, false, second)
            : double.PositiveInfinity;

    /// <summary>
    /// Steps the engine with <paramref name="step"/> (one second each) for at most <paramref name="withinSeconds"/> until the
    /// pair's wait cycle is announced, failing if their outlines ever touch on the way or the line never comes; then deletes
    /// <paramref name="pair"/>'s <c>Deleted</c> aircraft as the instructor's <c>DEL</c> does.
    /// </summary>
    /// <returns>How many seconds it stepped.</returns>
    internal static int AssertAmberThenDelete(SimulationEngine engine, (string Kept, string Deleted) pair, Action step, int withinSeconds)
    {
        for (int second = 0; second <= withinSeconds; second++)
        {
            double clearanceFt = ClearanceFt(engine, pair.Kept, pair.Deleted);
            Assert.True(clearanceFt > 0.0, $"{pair.Kept}/{pair.Deleted} outlines touched ({clearanceFt:F2} ft) {second} s into the standoff");
            if (IsAnnounced(engine, pair.Kept, pair.Deleted))
            {
                engine.DeleteAircraft(pair.Deleted, "DEL");
                Assert.Null(engine.FindAircraft(pair.Deleted));
                return second;
            }

            step();
        }

        Assert.Fail($"no amber wait-cycle line for {pair.Kept}/{pair.Deleted} within {withinSeconds} s");
        return withinSeconds;
    }
}
