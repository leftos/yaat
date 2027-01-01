using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>What auto-cross's cover of a runway does to a <c>FOLLOWG</c> follower short of its bars, and what it never covers.</summary>
public sealed class AutoCrossFollowerCoverTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    /// <summary>
    /// A new follow starts with the nose past the hold line of the runway that is now the follower's departure runway: no crossing of
    /// that runway is auto-cross's to give.
    /// </summary>
    [Fact]
    public void TheDepartureRunway_NeverJoinsTheCrossingClearance()
    {
        if (RollingUpToOneLeft(firmStopMakesTheLine: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        RunwayInfo oneLeft = SfoGroundHarness.Runway("1L");
        Assert.True(StepUntil(ground, () => NoseStopInside(ground.Layout, oneLeft, follower, 0.0)), "the nose never passed 1L's hold line");
        AssertSent(ground, Follower, "RWY 1L");
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        for (int step = 0; step < 4; step++)
        {
            ground.Engine.TickPhysics(0.25);
            AssertNotClearedAcross(follower, oneLeft);
        }
    }

    private static void AssertNotClearedAcross(AircraftState follower, RunwayInfo runway)
    {
        IEnumerable<FollowingPhase> follows = follower.Phases?.Phases.OfType<FollowingPhase>() ?? [];
        Assert.DoesNotContain(follows.SelectMany(static follow => follow.CrossingClearedRunways), cleared => cleared.Overlaps(runway.Id));
    }

    /// <summary>Steps the world a physics sub-tick at a time, finer than the second in which the crossing would be committed.</summary>
    private static bool StepUntil(SfoGround ground, Func<bool> done)
    {
        for (int step = 0; step < HeldSeconds * 4; step++)
        {
            ground.Engine.TickPhysics(0.25);
            if (done())
            {
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void NoRoomPastTwoCoveredParallels_TheFollowerWaitsAtTheFirst()
    {
        if (SfoGroundHarness.Build(Output, AutoCrossRunwayMode.All) is not { } ground)
        {
            return;
        }

        // B runs right behind 28L where K ends: K's follower has no room to stand between 28L and the leader's way on B, but between
        // the two runways it has.
        SfoGroundHarness.SpawnAtJunction(ground, Leader, Type, "B", "Q");
        AircraftState follower = SfoGroundHarness.SpawnAtJunction(ground, Follower, Type, "C", "K");
        AssertSent(ground, Leader, "TAXI B F RWY 28L");
        ground.Engine.TickOneSecond();
        AssertSent(ground, Leader, "HOLD");
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");

        HoldingShortPhase hold = TickToHoldAt(ground, follower, "28R");
        Assert.True(hold.IsWaitingForLead, "the follower does not wait at 28R for its leader");
        HoldAtTheBar(ground, follower, hold);
    }
}
