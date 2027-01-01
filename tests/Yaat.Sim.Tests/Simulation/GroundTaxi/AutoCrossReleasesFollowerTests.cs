using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A FOLLOWG follower held at a runway bar on its way behind its lead: auto-cross clearing that bar takes it across, and it goes on
/// following, as a CROSS does.
/// </summary>
public sealed class AutoCrossReleasesFollowerTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    private const string ActiveOnly = "28L";

    [Theory]
    [InlineData(AutoCrossRunwayMode.All)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly)]
    public void TurnedOn_TheHeldFollowerCrossesAndFollowsOn(AutoCrossRunwayMode mode)
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        ground.Engine.Scenario!.AutoCrossRunwayMode = mode;
        ground.Engine.World.ApplyAutoCrossToActiveTaxiRoutes(mode, ground.Engine.Scenario.ActiveRunways);

        AssertCrossesAndFollows(ground, follower);
    }

    [Fact]
    public void ArwyMakingTheRunwayInactive_ReleasesTheHeldFollower()
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SetMode(ground, AutoCrossRunwayMode.InactiveOnly, [new ActiveRunway("1L", ActiveRunwayUse.Both)]);
        ground.Engine.TickOneSecond();
        Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);

        SetMode(ground, AutoCrossRunwayMode.InactiveOnly, [new ActiveRunway(ActiveOnly, ActiveRunwayUse.Both)]);

        AssertCrossesAndFollows(ground, follower);
    }

    [Fact]
    public void TurnedOnAll_TheFollowerCrossesTheNextBarWithoutAHold()
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SetMode(ground, AutoCrossRunwayMode.All, []);

        AssertGetsOnOneRight(ground, follower);
    }

    [Fact]
    public void InactiveOnly_OneRightActive_TheFollowerHoldsThere()
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SetMode(ground, AutoCrossRunwayMode.InactiveOnly, [new ActiveRunway("1R", ActiveRunwayUse.Both)]);

        HoldingShortPhase hold = TickToHoldAt(ground, follower, "1R");
        Assert.False(hold.HoldShort.IsCleared);
        HoldAtTheBar(ground, follower, hold);
    }

    [Fact]
    public void ModeOn_FollowerWithNoAssignedRoute_HeldAtItsFollowBar_Crosses()
    {
        if (HeldAtTheFollowBarWithNoRoute() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SetMode(ground, AutoCrossRunwayMode.All, []);

        AssertCrossesAndFollows(ground, follower);
    }

    [Fact]
    public void FollowGAtACoveredBar_Crosses()
    {
        if (Stage(TaxiToOneLeftBar, "1L") is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower, _) = staged;
        ground.Engine.Scenario!.AutoCrossRunwayMode = AutoCrossRunwayMode.All;
        CommandResult result = ground.Engine.SendCommand(Follower, $"FOLLOWG {Leader}");
        Assert.True(result.Success, result.Message);
        Assert.Equal($"Follow {Leader}", result.Message);

        AssertCrossesAndFollows(ground, follower);
    }

    /// <summary>
    /// The follower sent off spot 3 by <c>FOLLOWG</c> alone, with no taxi route of its own, held by its follow at the first runway bar.
    /// </summary>
    private (SfoGround Ground, AircraftState Follower)? HeldAtTheFollowBarWithNoRoute()
    {
        if (SfoGroundHarness.Build(Output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1");
        AircraftState follower = SfoGroundHarness.SpawnAtSpot(ground, Follower, Type, "3");
        AssertSent(ground, Leader, LeaderDownF.Replace("RWY 28L", "RWY 28L CROSS 1L 1R", StringComparison.Ordinal));
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        int heldAt = SfoGroundHarness.TickUntil(ground.Engine, () => follower.Phases?.CurrentPhase is HoldingShortPhase, StageBudgetSeconds, null);
        Output.WriteLine($"held at +{heldAt}s: {follower.Phases?.CurrentPhase?.Name}");
        Assert.True(heldAt >= 0, $"never held at a bar: {follower.Phases?.CurrentPhase?.Name}");
        Assert.Null(follower.Ground.AssignedTaxiRoute);
        return (ground, follower);
    }

    private void AssertCrossesAndFollows(SfoGround ground, AircraftState follower)
    {
        int crossingAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => follower.Phases?.CurrentPhase is CrossingRunwayPhase,
            CrossBudgetSeconds,
            null
        );
        Output.WriteLine($"crossing at +{crossingAt}s: {follower.Phases?.CurrentPhase?.Name}");
        Assert.True(crossingAt >= 0, $"never crossed: {follower.Phases?.CurrentPhase?.Name}");

        int followingAt = SfoGroundHarness.TickUntil(ground.Engine, () => follower.Phases?.CurrentPhase is FollowingPhase, CrossBudgetSeconds, null);
        Assert.True(followingAt >= 0, $"did not go on following: {follower.Phases?.CurrentPhase?.Name}");
    }
}
