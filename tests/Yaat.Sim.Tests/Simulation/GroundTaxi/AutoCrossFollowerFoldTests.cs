using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The <c>CROSS</c> behind a <c>FOLLOWG</c> that auto-cross makes redundant is folded away as the follow starts, given at once or
/// fired from the queue, so no stale crossing waits behind the follow; every other <c>CROSS</c> stays.
/// </summary>
public sealed class AutoCrossFollowerFoldTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    [Theory]
    [InlineData("FOLLOWG LED1; CROSS 1L", 0)]
    [InlineData("AT F1 FOLLOWG LED1; CROSS 1L", 0)]
    [InlineData("AT F1 FOLLOWG LED1; CROSS 1L; CROSS 1R", 0)]
    [InlineData("WAIT 10 FOLLOWG LED1; CROSS 1L", 0)]
    [InlineData("FOLLOWG LED1; CROSS", 0)]
    [InlineData("FOLLOWG LED1; CROSS 1L HS 1R", 1)]
    [InlineData("AT F1 FOLLOWG LED1; CROSS 1L HS 1R", 1)]
    [InlineData("FOLLOWG LED1; AT F CROSS 1L", 1)]
    [InlineData("AT F1 FOLLOWG LED1; AT F CROSS 1L", 1)]
    public void ACrossBehindTheFollow_IsFoldedOnlyWhenRedundant(string transmission, int waiting)
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, transmission);
        TickToTheFollow(ground, follower);

        Assert.Equal(waiting, Waiting(follower));
    }

    [Theory]
    [InlineData("FOLLOWG LED1; CROSS 1L")]
    [InlineData("AT F1 FOLLOWG LED1; CROSS 1L")]
    public void ACrossOfAnUncoveredRunway_Stays(string transmission)
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.InactiveOnly) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SetMode(ground, AutoCrossRunwayMode.InactiveOnly, [new ActiveRunway("1L", ActiveRunwayUse.Both)]);
        AssertSent(ground, Follower, transmission);
        TickToTheFollow(ground, follower);

        Assert.Equal(1, Waiting(follower));
    }

    [Fact]
    public void ACrossOfATransmissionOfItsOwn_Stays()
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"AT F1 FOLLOWG {Leader}");
        AssertSent(ground, Follower, "AT F HOLD; CROSS 1L");
        TickToTheFollow(ground, follower);

        Assert.Equal(2, Waiting(follower));
    }

    [Theory]
    [InlineData("FOLLOWG LED1; CROSS 1L; HOLD")]
    [InlineData("AT F1 FOLLOWG LED1; CROSS 1L; HOLD")]
    public void AStepBehindTheFoldedCross_WaitsForTheCrossing(string transmission)
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, transmission);
        TickToTheFollow(ground, follower);
        CommandBlock hold = Assert.Single(follower.Queue.Blocks, static block => !block.IsApplied);

        RunwayInfo oneLeft = SfoGroundHarness.Runway("1L");
        bool beenOnOneLeft = false;
        int heldAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
            {
                beenOnOneLeft |= RunwayOccupancy.IsOnPavement(follower, oneLeft);
                return hold.IsApplied;
            },
            StageBudgetSeconds,
            null
        );
        Assert.True(heldAt >= 0, "the HOLD never fired");
        Assert.True(beenOnOneLeft, "the HOLD fired before 1L was crossed");
        Assert.False(RunwayOccupancy.IsOnPavement(follower, oneLeft));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ACrossOfADepartureRunway_Stays(bool followerDeparts, bool leaderDeparts)
    {
        if (SfoGroundHarness.Build(Output, AutoCrossRunwayMode.All) is not { } ground)
        {
            return;
        }

        SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1");
        AircraftState follower = SfoGroundHarness.SpawnAtSpot(ground, Follower, Type, "3");
        AssertSent(ground, Leader, leaderDeparts ? LeaderDownF : "TAXI A F");
        if (followerDeparts)
        {
            AssertSent(ground, Follower, TaxiToOneLeftBar);
        }

        ground.Engine.TickOneSecond();
        AssertSent(ground, Follower, $"FOLLOWG {Leader}; CROSS 28L");

        Assert.Equal(1, Waiting(follower));
    }

    private static int Waiting(AircraftState follower) => follower.Queue.Blocks.Count(static block => !block.IsApplied);

    private static void TickToTheFollow(SfoGround ground, AircraftState follower)
    {
        if (follower.Phases?.CurrentPhase is FollowingPhase)
        {
            return;
        }

        int followingAt = SfoGroundHarness.TickUntil(ground.Engine, () => follower.Phases?.CurrentPhase is FollowingPhase, StageBudgetSeconds, null);
        Assert.True(followingAt >= 0, $"the follow never started: {follower.Phases?.CurrentPhase?.Name}");
    }
}
