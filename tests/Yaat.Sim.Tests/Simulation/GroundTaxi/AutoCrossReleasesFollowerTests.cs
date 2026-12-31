using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A FOLLOWG follower held at a runway bar on its way behind its lead: auto-cross clearing that bar takes it across, and it goes on
/// following, as a CROSS does.
/// </summary>
public sealed class AutoCrossReleasesFollowerTests(ITestOutputHelper output) : FollowGroundAtRunwayBarTestBase(output)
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
        SimScenarioState scenario = ground.Engine.Scenario!;
        scenario.AutoCrossRunwayMode = AutoCrossRunwayMode.InactiveOnly;
        ground.Engine.World.ApplyAutoCrossToActiveTaxiRoutes(
            scenario.AutoCrossRunwayMode,
            ActiveRunways.Empty.With("SFO", [new ActiveRunway("1L", ActiveRunwayUse.Both)])
        );
        ground.Engine.TickOneSecond();
        Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);

        ground.Engine.World.ApplyAutoCrossToActiveTaxiRoutes(
            scenario.AutoCrossRunwayMode,
            ActiveRunways.Empty.With("SFO", [new ActiveRunway(ActiveOnly, ActiveRunwayUse.Both)])
        );

        AssertCrossesAndFollows(ground, follower);
    }

    private (SfoGround Ground, AircraftState Follower)? HeldBehindTheLead()
    {
        if (Stage(TaxiToOneLeftBar, "1L") is not { } staged)
        {
            return null;
        }

        AssertSent(staged.Ground, Follower, $"FOLLOWG {Leader}");
        Assert.IsType<HoldingShortPhase>(staged.Follower.Phases?.CurrentPhase);
        return (staged.Ground, staged.Follower);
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
