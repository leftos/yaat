using Xunit;
using Yaat.Sim.Phases.Tower;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Which way along the runway a leader goes is judged by its track: neither a crabbed nose nor the drift of a slow climb-out
/// in a crosswind turns a leader that flies away into one that comes the other way.
/// </summary>
public class PrecedingDepartureDirectionTests
{
    [Theory]
    [InlineData(0, 0, false)]
    [InlineData(25, 0, false)]
    [InlineData(0, 29, false)]
    [InlineData(0, -60, false)]
    [InlineData(180, 180, true)]
    [InlineData(180, 151, true)]
    public void LeaderComesTheOtherWay_OnlyWhenItsTrackPointsBackUpTheRunway(double noseOffDeg, double trackOffDeg, bool isOpposite)
    {
        ShortFinalArrival.Spawned? spawned = ShortFinalArrival.SpawnClearedToLand("SFO", "28R", "C172", "TST1", 3.0);
        Assert.NotNull(spawned);
        AircraftState leader = spawned.Aircraft;
        double runwayDeg = spawned.Runway.TrueHeading.Degrees;
        leader.TrueHeading = new TrueHeading(runwayDeg + noseOffDeg);
        leader.TrueTrack = new TrueHeading(runwayDeg + trackOffDeg);

        Assert.Equal(isOpposite, PrecedingDepartureBlock.IsOppositeDirection(leader, spawned.Runway));
    }
}
