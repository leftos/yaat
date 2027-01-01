using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The bare <c>CROSS</c> and the runway <c>HS</c> chained right behind a <c>FOLLOWG</c>: they are the follow's as it starts, given at
/// once or fired from the queue, and whatever the auto-cross mode; anything else stays queued.
/// </summary>
public sealed class AutoCrossFollowerChainTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    /// <summary>The runways in use, by case.</summary>
    private static List<ActiveRunway> InUse(string? runway) => runway is null ? [] : [new ActiveRunway(runway, ActiveRunwayUse.Both)];

    public static TheoryData<string, AutoCrossRunwayMode, string?> BareCrossCases()
    {
        var rows = new TheoryData<string, AutoCrossRunwayMode, string?>();
        foreach (string ahead in Aheads)
        {
            rows.Add(ahead, AutoCrossRunwayMode.All, null);
            rows.Add(ahead, AutoCrossRunwayMode.InactiveOnly, "1R");
            rows.Add(ahead, AutoCrossRunwayMode.InactiveOnly, "1L");
            rows.Add(ahead, AutoCrossRunwayMode.Off, null);
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(BareCrossCases))]
    public void BareCrossWhileRolling_IsForTheNextRunwayAlone(string ahead, AutoCrossRunwayMode mode, string? inUse)
    {
        if (Rolling(mode, InUse(inUse)) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"{ahead}FOLLOWG {Leader}; CROSS");
        TickToTheFollow(ground, follower);
        Assert.Equal(0, Waiting(follower));

        // With 1L behind it, 1R is not to be crossed on the same CROSS: one that is not covered holds it, a covered one its HS.
        AssertGetsOn(ground, follower, "1L");
        SetMode(ground, AutoCrossRunwayMode.InactiveOnly, InUse("1R"));
        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
    }

    [Theory]
    [InlineData(AutoCrossRunwayMode.All, null, true)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly, "1R", false)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly, "1L", true)]
    [InlineData(AutoCrossRunwayMode.Off, null, false)]
    public void BareCrossAtTheBar_IsForTheHeldRunwayAlone(AutoCrossRunwayMode mode, string? inUse, bool holdShortGiven)
    {
        if (Stage(TaxiToOneLeftBar, "1L") is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower, _) = staged;

        // Set without the re-evaluation of a mode change, which would take the aircraft across ahead of its follow.
        SimScenarioState scenario = ground.Engine.Scenario!;
        scenario.AutoCrossRunwayMode = mode;
        scenario.ActiveRunways = ActiveRunways.Empty.With("SFO", InUse(inUse));
        AssertSent(ground, Follower, $"FOLLOWG {Leader}; CROSS");
        int crossingAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => follower.Phases?.CurrentPhase is CrossingRunwayPhase,
            CrossBudgetSeconds,
            null
        );
        Assert.True(crossingAt >= 0, $"never crossed 1L: {follower.Phases?.CurrentPhase?.Name}");
        Assert.Equal(0, Waiting(follower));
        if (holdShortGiven)
        {
            AssertSent(ground, Follower, "HS 1R");
        }

        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
    }

    [Fact]
    public void BareCrossAfterAnHsOfTheNextRunway_LiftsIt()
    {
        if (Rolling(AutoCrossRunwayMode.All, []) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "HS 1L");
        AssertSent(ground, Follower, $"FOLLOWG {Leader}; CROSS");

        Assert.Equal(0, Waiting(follower));
        Assert.False(follower.Ground.IsToldToHoldShortOf(OneLeft));
        AssertGetsOn(ground, follower, "1L");
    }

    public static TheoryData<string, string, AutoCrossRunwayMode, int, bool> ChainCases()
    {
        var rows = new TheoryData<string, string, AutoCrossRunwayMode, int, bool>();
        foreach (string ahead in Aheads)
        {
            foreach (AutoCrossRunwayMode mode in Enum.GetValues<AutoCrossRunwayMode>())
            {
                int uncovered = mode == AutoCrossRunwayMode.All ? 0 : 1;
                rows.Add(ahead, "HS 1R", mode, 0, true);
                rows.Add(ahead, "CROSS 1L; HS 1R", mode, uncovered, true);
                rows.Add(ahead, "HS F", mode, 1, false);
                rows.Add(ahead, "AT F HS 1R", mode, 1, false);
                rows.Add(ahead, "CROSS 1L HS 1R", mode, 1, false);
                rows.Add(ahead, "AT F CROSS 1L", mode, 1, false);
            }
        }

        return rows;
    }

    /// <summary>1L is in use, so the inactive-only mode does not cover it.</summary>
    [Theory]
    [MemberData(nameof(ChainCases))]
    public void WhatTheStartingFollowTakes(string ahead, string chained, AutoCrossRunwayMode mode, int waiting, bool heldShort)
    {
        if (Rolling(mode, InUse("1L")) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"{ahead}FOLLOWG {Leader}; {chained}");
        TickToTheFollow(ground, follower);

        Assert.Equal(waiting, Waiting(follower));
        Assert.Equal(heldShort, follower.Ground.IsToldToHoldShortOf(OneRight));
    }

    [Theory]
    [InlineData("FOLLOWG LED1; HS 1R")]
    [InlineData("AT F1 FOLLOWG LED1; HS 1R")]
    [InlineData("FOLLOWG LED1; CROSS 1L; HS 1R")]
    public void ChainedHs_HoldsUnderAutoCross(string transmission)
    {
        if (Rolling(AutoCrossRunwayMode.All, []) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, transmission);
        TickToTheFollow(ground, follower);

        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
    }

    [Fact]
    public void ChainedHsOfTheHeldRunway_KeepsTheFollowerAtTheBar()
    {
        if (Stage(TaxiToOneLeftBar, "1L") is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower, _) = staged;
        ground.Engine.Scenario!.AutoCrossRunwayMode = AutoCrossRunwayMode.All;
        AssertSent(ground, Follower, $"FOLLOWG {Leader}; HS 1L");

        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1L"));
    }

    [Fact]
    public void CrossAfterTheChainedHsOfTheSameRunway_IsTheLastWord()
    {
        if (Rolling(AutoCrossRunwayMode.All, []) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"FOLLOWG {Leader}; HS 1L; CROSS 1L");
        int onAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1L")),
            CrossBudgetSeconds,
            null
        );

        Assert.True(onAt > 0, $"never got on 1L: {follower.Phases?.CurrentPhase?.Name}");
        Assert.False(follower.Ground.IsToldToHoldShortOf(OneLeft));
    }

    [Fact]
    public void AnHsOfATransmissionOfItsOwn_Stays()
    {
        if (Rolling(AutoCrossRunwayMode.All, []) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"AT F1 FOLLOWG {Leader}");
        AssertSent(ground, Follower, "AT F HOLD; HS 1R");
        TickToTheFollow(ground, follower);

        Assert.Equal(2, Waiting(follower));
        Assert.False(follower.Ground.IsToldToHoldShortOf(OneRight));
    }

    /// <summary>
    /// A <c>FOLLOWG</c> that itself waited for a crossing takes what is chained behind it, a bare <c>CROSS</c> for the next runway.
    /// </summary>
    [Theory]
    [InlineData("CROSS 1L; FOLLOWG LED1; CROSS", "Cross runway 1R")]
    [InlineData("CROSS 1L; FOLLOWG LED1; HS 1R", "Hold short of runway 1R")]
    public void BehindAFollowThatWaitedForACrossing_TheChainIsTheFollowsAndIsSaid(string transmission, string said)
    {
        if (Stage(TaxiToOneLeftBar, "1L") is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower, _) = staged;
        List<string> lines = [];
        ground.Engine.TerminalEntryEmitted += entry => lines.Add(entry.Message);
        AssertSent(ground, Follower, transmission);
        TickToTheFollow(ground, follower);
        ground.Engine.TickOneSecond();
        lines.ForEach(Output.WriteLine);

        Assert.Equal(0, Waiting(follower));
        Assert.Contains(lines, line => line.Contains($"Follow {Leader}", StringComparison.Ordinal) && line.Contains(said, StringComparison.Ordinal));
        if (transmission.Contains("HS", StringComparison.Ordinal))
        {
            SetMode(ground, AutoCrossRunwayMode.All, []);
            HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
        }
        else
        {
            AssertGetsOnOneRight(ground, follower);
        }
    }

    [Fact]
    public void BehindAFollowThatWaitedForACrossing_TheStepsBehindWaitForTheNewCrossing()
    {
        if (Stage(TaxiToOneLeftBar, "1L") is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower, _) = staged;
        AssertSent(ground, Follower, $"CROSS 1L; FOLLOWG {Leader}; CROSS; HOLD");
        CommandBlock hold = follower.Queue.Blocks[^1];
        TickToTheFollow(ground, follower);
        Assert.False(hold.IsApplied, "the HOLD fired on the crossing that was over");

        AssertGetsOnOneRight(ground, follower);
        int heldAt = SfoGroundHarness.TickUntil(ground.Engine, () => hold.IsApplied, CrossBudgetSeconds, null);
        Assert.True(heldAt >= 0, "the HOLD never fired");
        Assert.False(RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1R")));
    }

    [Fact]
    public void AHsBehindACrossingAndAFollow_HoldsOnAStaleRoute()
    {
        if (HeldAtOneLeftOnAStaleRoute() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SpawnAheadOnF(ground, follower);
        ground.Engine.Scenario!.AutoCrossRunwayMode = AutoCrossRunwayMode.All;
        AssertSent(ground, Follower, $"CROSS 1L; FOLLOWG {SecondLeader}; HS 1R");

        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("AT F1 ")]
    public void ASecondFollowInTheChain_TakesTheCrossBehindIt(string ahead)
    {
        if (Rolling(AutoCrossRunwayMode.Off, []) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SpawnSecondLeader(ground);
        AssertSent(ground, Follower, $"{ahead}FOLLOWG {Leader}; CROSS; FOLLOWG {SecondLeader}; CROSS");
        SfoGroundHarness.TickUntil(
            ground.Engine,
            () => follower.Phases?.CurrentPhase is FollowingPhase { TargetCallsign: SecondLeader } or HoldingShortPhase,
            StageBudgetSeconds,
            null
        );
        Assert.Equal(SecondLeader, Assert.IsType<FollowingPhase>(follower.Phases?.CurrentPhase).TargetCallsign);

        AssertGetsOnOneRight(ground, follower);
        Assert.Equal(0, Waiting(follower));
    }

    [Theory]
    [InlineData("CROSS", "Cross runway 1L/19R")]
    [InlineData("HS 1R", "Hold short of runway 1R")]
    public void WhatAFollowFiredFromTheQueueTook_IsSaid(string chained, string said)
    {
        if (Rolling(AutoCrossRunwayMode.Off, []) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        List<string> lines = [];
        ground.Engine.TerminalEntryEmitted += entry => lines.Add(entry.Message);
        AssertSent(ground, Follower, $"AT F1 FOLLOWG {Leader}; {chained}");
        TickToTheFollow(ground, follower);
        ground.Engine.TickOneSecond();
        lines.ForEach(Output.WriteLine);

        Assert.Contains($"[Executing] Follow {Leader} ; then {said}", lines);
    }

    /// <summary>What stands ahead of the <c>FOLLOWG</c>: nothing, or a condition it waits for.</summary>
    private static readonly string[] Aheads = ["", "AT F1 ", "WAIT 10 "];

    private static readonly RunwayIdentifier OneLeft = RunwayIdentifier.Parse("1L");
    private static readonly RunwayIdentifier OneRight = RunwayIdentifier.Parse("1R");

    /// <summary>The follower rolling on its own taxi route, its leader cleared across both runways.</summary>
    private (SfoGround Ground, AircraftState Follower)? Rolling(AutoCrossRunwayMode mode, IReadOnlyList<ActiveRunway> inUse)
    {
        if (RollingOnItsTaxi(mode) is not { } staged)
        {
            return null;
        }

        SetMode(staged.Ground, mode, inUse);
        if (mode != AutoCrossRunwayMode.All)
        {
            AssertSent(staged.Ground, Leader, "CROSS 1L 1R");
        }

        return staged;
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
