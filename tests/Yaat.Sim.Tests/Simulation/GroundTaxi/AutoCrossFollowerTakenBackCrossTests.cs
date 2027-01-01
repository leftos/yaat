using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// An <c>HS</c> of the runway a <c>FOLLOWG</c> follower waits at, already cleared across it, takes that clearance back: it holds there
/// however far its lead gets ahead, until a new <c>CROSS</c>.
/// </summary>
public sealed partial class AutoCrossFollowerTakenBackCrossTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    private static readonly RunwayIdentifier OneLeft = RunwayIdentifier.Parse("1L");
    private static readonly RunwayIdentifier OneRight = RunwayIdentifier.Parse("1R");

    /// <summary>How the follower came by its crossing of 1L.</summary>
    public enum Crossing
    {
        Typed,
        Chained,
        ByAutoCross,
    }

    [Theory]
    [InlineData(Crossing.Typed, AutoCrossRunwayMode.Off, "HS 1L", false)]
    [InlineData(Crossing.Typed, AutoCrossRunwayMode.Off, "HS 1L", true)]
    [InlineData(Crossing.Typed, AutoCrossRunwayMode.Off, "RES HS 1L", false)]
    [InlineData(Crossing.Typed, AutoCrossRunwayMode.Off, "CROSS 1R HS 1L", false)]
    [InlineData(Crossing.Typed, AutoCrossRunwayMode.Off, "CROSS 1R HS 1L", true)]
    [InlineData(Crossing.Typed, AutoCrossRunwayMode.Off, "RES CROSS 1R HS 1L", false)]
    [InlineData(Crossing.Chained, AutoCrossRunwayMode.Off, "RES CROSS 1R HS 1L", true)]
    [InlineData(Crossing.Chained, AutoCrossRunwayMode.Off, "HS 1L", false)]
    [InlineData(Crossing.Chained, AutoCrossRunwayMode.Off, "RES HS 1L", true)]
    [InlineData(Crossing.Chained, AutoCrossRunwayMode.Off, "CROSS 1R HS 1L", false)]
    [InlineData(Crossing.Typed, AutoCrossRunwayMode.All, "HS 1L", false)]
    [InlineData(Crossing.Typed, AutoCrossRunwayMode.All, "HS 1L", true)]
    [InlineData(Crossing.Typed, AutoCrossRunwayMode.All, "RES HS 1L", false)]
    [InlineData(Crossing.Typed, AutoCrossRunwayMode.All, "CROSS 1R HS 1L", false)]
    [InlineData(Crossing.ByAutoCross, AutoCrossRunwayMode.All, "HS 1L", false)]
    [InlineData(Crossing.ByAutoCross, AutoCrossRunwayMode.All, "HS 1L", true)]
    [InlineData(Crossing.ByAutoCross, AutoCrossRunwayMode.All, "CROSS 1R HS 1L", false)]
    public void HsWaitingForTheLead_HoldsUntilANewCross(Crossing given, AutoCrossRunwayMode mode, string holdShort, bool restored)
    {
        if (WaitingAtOneLeft(given, mode) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = restored ? Restored(staged.Ground, mode) : staged;
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);
        AssertSent(ground, Follower, holdShort);
        AssertCrossingTakenBack(follower, hold, OneLeft);
        HoldWhileTheLeadPasses(ground, follower, hold);

        AssertSent(ground, Follower, "CROSS 1L");
        ground.Engine.TickOneSecond();
        Assert.IsType<CrossingRunwayPhase>(follower.Phases.CurrentPhase);
        AssertGetsOn(ground, follower, "1L");
        int followingAt = SfoGroundHarness.TickUntil(ground.Engine, () => follower.Phases.CurrentPhase is FollowingPhase, CrossBudgetSeconds, null);
        Assert.True(followingAt >= 0, $"never followed on past 1L: {follower.Phases.CurrentPhase?.Name}");
        Assert.Single(
            follower.Phases.Phases.OfType<CrossingRunwayPhase>(),
            static crossing => RunwayIdentifier.Parse(crossing.RunwayId!).Overlaps(OneLeft)
        );
        Assert.False(follower.Ground.IsToldToHoldShortOf(OneLeft));
        if ((mode == AutoCrossRunwayMode.Off) && holdShort.Contains("CROSS 1R", StringComparison.Ordinal))
        {
            AssertGetsOnOneRight(ground, follower);
        }
    }

    /// <summary>At a bar its follow reached already cleared across, no crossing is queued yet, and the clearance goes all the same.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HsAtABarReachedCleared_HoldsUntilANewCross(bool restored)
    {
        if (WaitingAtOneRightReachedCleared() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = restored ? Restored(staged.Ground, AutoCrossRunwayMode.Off) : staged;
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);
        AssertSent(ground, Follower, "HS 1R");
        AssertCrossingTakenBack(follower, hold, OneRight);
        AssertSent(ground, Leader, "CROSS 1L 1R");
        HoldWhileTheLeadPasses(ground, follower, hold);

        AssertSent(ground, Follower, "CROSS 1R");
        ground.Engine.TickOneSecond();
        Assert.IsType<CrossingRunwayPhase>(follower.Phases.CurrentPhase);
        AssertGetsOnOneRight(ground, follower);
    }

    /// <summary>A RES that is refused at the bar takes nothing of the hold short it carries: the crossing stands.</summary>
    [Fact]
    public void HsInARefusedRes_LeavesTheCrossing()
    {
        if (WaitingAtOneLeft(Crossing.ByAutoCross, AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        CommandResult result = ground.Engine.SendCommand(Follower, "RES HS 1L");

        Assert.False(result.Success, result.Message);
        Assert.Equal("unable, holding short of 1L — issue CROSS 1L", result.Message);
        Assert.False(follower.Ground.IsToldToHoldShortOf(OneLeft));
        AssertGetsOn(ground, follower, "1L", StageBudgetSeconds);
    }

    /// <summary>Rolling up to 1L with its nose still short of the line, the follower stops there, however it came by the crossing.</summary>
    [Theory]
    [InlineData(false, "HS 1L")]
    [InlineData(false, "RES HS 1L")]
    [InlineData(false, "CROSS 1R HS 1L")]
    [InlineData(true, "HS 1L")]
    [InlineData(true, "RES HS 1L")]
    [InlineData(true, "CROSS 1R HS 1L")]
    public void HsRollingUp_Holds(bool typedCross, string holdShort)
    {
        if (RollingUpToOneLeft(firmStopMakesTheLine: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        if (typedCross)
        {
            AssertSent(ground, Follower, "CROSS 1L");
            SetMode(ground, AutoCrossRunwayMode.Off, []);
        }

        AssertSent(ground, Follower, holdShort);
        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1L"));
        AssertSent(ground, Leader, "CROSS 1L 1R");
        AssertSent(ground, Follower, "CROSS 1L");
        AssertGetsOn(ground, follower, "1L", StageBudgetSeconds);
    }

    /// <summary>With its nose over the line the hold short comes too late, and the follower goes on across.</summary>
    [Theory]
    [InlineData(AutoCrossRunwayMode.Off, "HS 1L")]
    [InlineData(AutoCrossRunwayMode.Off, "RES HS 1L")]
    [InlineData(AutoCrossRunwayMode.Off, "CROSS 1R HS 1L")]
    [InlineData(AutoCrossRunwayMode.All, "HS 1L")]
    [InlineData(AutoCrossRunwayMode.All, "RES HS 1L")]
    [InlineData(AutoCrossRunwayMode.All, "CROSS 1R HS 1L")]
    public void HsWithTheNoseOverTheLine_IsTooLate(AutoCrossRunwayMode mode, string holdShort)
    {
        if (HeldAtOneLeftOnAStaleRoute() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SetMode(ground, mode, []);
        if (mode == AutoCrossRunwayMode.Off)
        {
            AssertSent(ground, Follower, "CROSS 1L");
        }

        int overAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => FollowingPhase.IsInsideRunway(follower, ground.Layout, OneLeft),
            CrossBudgetSeconds,
            null
        );
        Assert.True(overAt >= 0, $"never over the line of 1L: {follower.Phases?.CurrentPhase?.Name}");

        CommandResult result = ground.Engine.SendCommand(Follower, holdShort);
        Assert.False(result.Success, result.Message);
        Assert.Equal("Already entered RWY 1L; use HOLD or issue a new TAXI", result.Message);
        AssertGetsOn(ground, follower, "1L");
    }

    /// <summary>Once the crossing has begun the hold short comes too late, the nose over the line yet or not.</summary>
    [Fact]
    public void HsWithTheCrossingBegun_IsTooLate()
    {
        if (CrossingOneLeftOnAStaleRoute() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        CommandResult result = ground.Engine.SendCommand(Follower, "HS 1L");

        Assert.False(result.Success, result.Message);
        Assert.Equal("Already entered RWY 1L; use HOLD or issue a new TAXI", result.Message);
        AssertGetsOn(ground, follower, "1L");
    }

    private static void AssertCrossingTakenBack(AircraftState follower, HoldingShortPhase hold, RunwayIdentifier runway)
    {
        Assert.True(follower.Ground.IsToldToHoldShortOf(runway));
        Assert.False(hold.HoldShort.IsCleared, "the hold short reads as cleared");
        Assert.False(hold.IsWaitingForLead, "the hold still waits for the lead, not for a clearance");
        AssertFollowArmedBehindHold(follower.Phases!);
        FollowingPhase follow = Assert.IsType<FollowingPhase>(follower.Phases!.Phases[^1]);
        Assert.DoesNotContain(follow.BeenOnClearedRunways, runway.Overlaps);
        Assert.DoesNotContain(follow.CrossingClearedRunways, runway.Overlaps);
    }

    private static void HoldWhileTheLeadPasses(SfoGround ground, AircraftState follower, HoldingShortPhase hold)
    {
        for (int second = 1; second <= LeadPassesSeconds; second++)
        {
            ground.Engine.TickOneSecond();
            Assert.Same(hold, follower.Phases?.CurrentPhase);
        }
    }

    private (SfoGround Ground, AircraftState Follower) Restored(SfoGround ground, AutoCrossRunwayMode mode)
    {
        StateSnapshotDto snapshot = ground.Engine.CaptureSnapshot();
        SfoGround restored = Assert.IsType<SfoGround>(SfoGroundHarness.Build(Output, mode));
        restored.Engine.RestoreFromSnapshot(snapshot);
        return (restored, Assert.IsType<AircraftState>(restored.Engine.FindAircraft(Follower)));
    }

    /// <summary>
    /// The follower waiting at 1L on F1 with its crossing of 1L given, its first lead gone and the next one, cleared across both runways,
    /// still far short of where F1 meets its way.
    /// </summary>
    private (SfoGround Ground, AircraftState Follower)? WaitingAtOneLeft(Crossing given, AutoCrossRunwayMode mode)
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return null;
        }

        (SfoGround ground, AircraftState follower) = staged;
        ground.Engine.World.RemoveAircraft(Leader);
        ground.Engine.TickOneSecond();
        SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1");
        AssertSent(ground, Leader, $"{LeaderDownF} CROSS 1L 1R");
        AssertSent(ground, Follower, given == Crossing.Chained ? $"FOLLOWG {Leader}; CROSS 1L" : $"FOLLOWG {Leader}");
        if (given == Crossing.Typed)
        {
            AssertSent(ground, Follower, "CROSS 1L");
        }

        SetMode(ground, mode, []);
        ground.Engine.TickOneSecond();
        ground.Engine.TickOneSecond();
        AssertWaitsForItsLead(follower);
        return (ground, follower);
    }

    /// <summary>The follower cleared across 1L and 1R on its way, waiting at 1R for a lead coming down F behind it.</summary>
    private (SfoGround Ground, AircraftState Follower)? WaitingAtOneRightReachedCleared()
    {
        if (StageCachedWaitVerdict() is not { } staged)
        {
            return null;
        }

        TickToHoldAt(staged.Ground, staged.Follower, "1R");
        staged.Ground.Engine.TickOneSecond();
        AssertWaitsForItsLead(staged.Follower);
        return (staged.Ground, staged.Follower);
    }

    private static void AssertWaitsForItsLead(AircraftState follower) =>
        Assert.True(Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase).IsWaitingForLead, "the follower does not wait for its lead");

    /// <summary>How long (s) the lead is given to taxi past the merge, which takes a follower with its crossing off the bar.</summary>
    private const int LeadPassesSeconds = 240;
}
