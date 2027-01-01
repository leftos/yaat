using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// What ends a runway hold short a <c>FOLLOWG</c> follower was given, and what keeps it: each ends with its own crossing clearance, a new
/// taxi clearance, a line-up or takeoff clearance as it applies, and a <c>FOLLOWG</c> to another aircraft, whose answer names it.
/// </summary>
public sealed class AutoCrossFollowerHoldShortEndsTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    private static readonly RunwayIdentifier OneLeft = RunwayIdentifier.Parse("1L");
    private static readonly RunwayIdentifier OneRight = RunwayIdentifier.Parse("1R");

    [Theory]
    [InlineData("CROSS 1R", false)]
    [InlineData("CROSS 1L", true)]
    [InlineData("TAXI A F1 F RWY 28L", false)]
    [InlineData("TAXIAUTO 28L", false)]
    [InlineData("RTAXI A F1 F", false)]
    [InlineData("FOLLOWG LED1", true)]
    [InlineData("HOLD", true)]
    public void ACommandToTheRollingFollower_EndsOrKeepsIt(string command, bool kept)
    {
        if (TakenOnItsTaxi() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, command);

        Assert.Equal(kept, follower.Ground.IsToldToHoldShortOf(OneRight));
    }

    [Fact]
    public void ResAcrossTheRunway_EndsIt()
    {
        if (TakenOnItsTaxi() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        TickToHoldAt(ground, follower, "1R");
        AssertSent(ground, Follower, "RES CROSS 1R");

        Assert.False(follower.Ground.IsToldToHoldShortOf(OneRight));
    }

    /// <summary>
    /// With its follow over, by a HOLD at the bar or its lead gone, a crossing of the runway ends the taxi route's copy with it: the next
    /// follow crosses.
    /// </summary>
    [Theory]
    [InlineData(false, "CROSS 1R")]
    [InlineData(true, "CROSS 1R")]
    [InlineData(true, "RES CROSS 1R")]
    public void ACrossingWithTheFollowOver_EndsItForTheNextFollow(bool leadGone, string crossing)
    {
        if (HeldByItWithTheFollowOver(leadGone) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, crossing);
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");

        Assert.False(follower.Ground.IsToldToHoldShortOf(OneRight));
        AssertGetsOnOneRight(ground, follower);
    }

    /// <summary>After a HOLD at the bar the RES is refused, and a refused one ends nothing.</summary>
    [Fact]
    public void ARefusedResAfterAHoldAtTheBar_KeepsIt()
    {
        if (HeldByItWithTheFollowOver(leadGone: false) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        Assert.False(ground.Engine.SendCommand(Follower, "RES CROSS 1R").Success);
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");

        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
    }

    [Theory]
    [InlineData("LUAW")]
    [InlineData("CTO")]
    public void ALineUpOrTakeoffClearance_EndsIt(string clearance)
    {
        if (AtTheDepartureBar() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        AssertSent(ground, Follower, clearance);

        Assert.Empty(aircraft.Ground.RunwayHoldShorts);
    }

    [Fact]
    public void ALineUpClearanceBehindACondition_EndsItAsItApplies()
    {
        if (AtTheDepartureBar() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        AssertSent(ground, Follower, "WAIT 10 LUAW");
        ground.Engine.TickOneSecond();
        Assert.True(aircraft.Ground.IsToldToHoldShortOf(OneRight));

        int endedAt = SfoGroundHarness.TickUntil(ground.Engine, () => aircraft.Ground.RunwayHoldShorts.Count == 0, HeldSeconds, null);
        Assert.True(endedAt > 0, $"the line-up clearance never ended it: {aircraft.Phases?.CurrentPhase?.Name}");
    }

    [Fact]
    public void AFollowOfTheSameLead_KeepsItAndSaysNothing()
    {
        if (TakenOnItsTaxi() is not { } staged)
        {
            return;
        }

        Assert.Equal("Follow LED1", Sent(staged.Ground, $"FOLLOWG {Leader}"));
    }

    [Fact]
    public void AFollowOfAnother_EndsItAndNamesIt()
    {
        if (TakenOnItsTaxi() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SpawnAnotherLead(ground);

        Assert.Equal("Follow LED2, hold short of runway 1R ended", Sent(ground, $"FOLLOWG {SecondLeader}"));
        Assert.Empty(follower.Ground.RunwayHoldShorts);
        Assert.Equal("Follow LED1", Sent(ground, $"FOLLOWG {Leader}"));
        AssertGetsOnOneRight(ground, follower);
    }

    [Fact]
    public void AFollowOfAnother_NamesEveryOneItEnds()
    {
        if (TakenOnItsTaxi() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "HS 1L");
        SpawnAnotherLead(ground);

        Assert.Equal("Follow LED2, hold short of runways 1R and 1L ended", Sent(ground, $"FOLLOWG {SecondLeader}"));
        Assert.Empty(follower.Ground.RunwayHoldShorts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHoldThenAFollow_KeepsItForTheSameLeadAlone(bool otherLead)
    {
        if (TakenOnItsTaxi() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        HoldToRest(ground, follower);
        SpawnAnotherLead(ground);
        AssertSent(ground, Follower, $"FOLLOWG {(otherLead ? SecondLeader : Leader)}");

        Assert.Equal(!otherLead, follower.Ground.IsToldToHoldShortOf(OneRight));
    }

    /// <summary>Given once the follow is broken off, rolling to a stop or at rest, it is for whichever aircraft is followed next.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GivenAfterTheHold_CountsForTheNextLead(bool atRest)
    {
        if (TakenOnItsTaxi() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        if (atRest)
        {
            HoldToRest(ground, follower);
        }
        else
        {
            AssertSent(ground, Follower, "HOLD");
        }

        AssertSent(ground, Follower, "HS 1R");
        HoldRest(ground, follower);
        SpawnAnotherLead(ground);

        Assert.Equal("Follow LED2", Sent(ground, $"FOLLOWG {SecondLeader}"));
        Assert.True(follower.Ground.IsToldToHoldShortOf(OneRight));
        Assert.Equal("Follow LED1, hold short of runway 1R ended", Sent(ground, $"FOLLOWG {Leader}"));
    }

    [Fact]
    public void ALeadDeletedThenAFollowOfAnother_EndsIt()
    {
        if (TakenOnItsTaxi() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        ground.Engine.World.RemoveAircraft(Leader);
        ground.Engine.TickOneSecond();
        Assert.True(follower.Ground.IsToldToHoldShortOf(OneRight));
        SpawnAnotherLead(ground);

        Assert.Equal("Follow LED2, hold short of runway 1R ended", Sent(ground, $"FOLLOWG {SecondLeader}"));
    }

    [Fact]
    public void ASnapshotRestored_StillKnowsTheLeadItWasGivenUnder()
    {
        if (TakenOnItsTaxi() is not { } staged)
        {
            return;
        }

        StateSnapshotDto snapshot = staged.Ground.Engine.CaptureSnapshot();
        SfoGround restored = Assert.IsType<SfoGround>(SfoGroundHarness.Build(Output, AutoCrossRunwayMode.Off));
        restored.Engine.RestoreFromSnapshot(snapshot);
        SpawnAnotherLead(restored);

        Assert.Equal("Follow LED2, hold short of runway 1R ended", Sent(restored, $"FOLLOWG {SecondLeader}"));
    }

    /// <summary>The hold short of the taxi route goes along into the first follow only: no later one reads it off the route again.</summary>
    [Fact]
    public void TheTaxiRoutesHoldShort_IsForTheFirstFollow()
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"{TaxiToOneLeftBar} HS 1L");
        SpawnAnotherLead(ground);
        Assert.Equal("Follow LED1", Sent(ground, $"FOLLOWG {Leader}"));
        Assert.True(follower.Ground.IsToldToHoldShortOf(OneLeft));
        Assert.Equal("Follow LED2, hold short of runway 1L ended", Sent(ground, $"FOLLOWG {SecondLeader}"));
        Assert.Equal("Follow LED1", Sent(ground, $"FOLLOWG {Leader}"));

        AssertGetsOn(ground, follower, "1L");
    }

    /// <summary>A HOLD at the bar, then an HS of it: a change of the mode does not take the aircraft across on its stale taxi route.</summary>
    [Fact]
    public void GivenAtTheBarAfterTheHold_StandsThroughAModeChange()
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);
        AssertSent(ground, Follower, "HOLD");
        AssertSent(ground, Follower, "HS 1L");
        SetMode(ground, AutoCrossRunwayMode.All, []);

        HoldAtTheBar(ground, follower, hold);
    }

    /// <summary>Held at the very bar: another lead ends the hold short there, and auto-cross takes the follower on.</summary>
    [Fact]
    public void AFollowOfAnotherAtTheBar_Crosses()
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"{TaxiToOneLeftBar} HS 1L");
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        TickToHoldAt(ground, follower, "1L");
        SpawnAheadOnF(ground, follower);

        Assert.Equal("Follow LED2, hold short of runway 1L ended", Sent(ground, $"FOLLOWG {SecondLeader}"));
        AssertGetsOn(ground, follower, "1L");
    }

    /// <summary>The follower behind its lead under auto-cross, a stale taxi route across 1L and 1R behind it, told to hold short of 1R.</summary>
    private (SfoGround Ground, AircraftState Follower)? TakenOnItsTaxi()
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return null;
        }

        AssertSent(staged.Ground, Follower, $"FOLLOWG {Leader}");
        AssertSent(staged.Ground, Follower, "HS 1R");
        return staged;
    }

    /// <summary>
    /// The follower held at 1R by its hold short, its follow ended by a HOLD or, with <paramref name="leadGone"/>, by its lead going, a lead
    /// of the same callsign then ahead on F.
    /// </summary>
    private (SfoGround Ground, AircraftState Follower)? HeldByItWithTheFollowOver(bool leadGone)
    {
        if (TakenOnItsTaxi() is not { } staged)
        {
            return null;
        }

        (SfoGround ground, AircraftState follower) = staged;
        TickToHoldAt(ground, follower, "1R");
        if (!leadGone)
        {
            AssertSent(ground, Follower, "HOLD");
            return staged;
        }

        ground.Engine.World.RemoveAircraft(Leader);
        ground.Engine.TickOneSecond();
        SpawnAheadOnF(ground, follower, Leader);
        return staged;
    }

    /// <summary>An aircraft with no taxi route at 28L's bar on T, told to hold short of 1R.</summary>
    private (SfoGround Ground, AircraftState Aircraft)? AtTheDepartureBar()
    {
        if (SfoGroundHarness.Build(Output, AutoCrossRunwayMode.All) is not { } ground)
        {
            return null;
        }

        AircraftState aircraft = SfoGroundHarness.SpawnAtHoldShort(ground, Follower, Type, ("28L", "T", "B"));
        AssertSent(ground, Follower, "RWY 28L");
        AssertSent(ground, Follower, "HS 1R");
        Assert.True(aircraft.Ground.IsToldToHoldShortOf(OneRight));
        return (ground, aircraft);
    }

    private void HoldToRest(SfoGround ground, AircraftState follower)
    {
        AssertSent(ground, Follower, "HOLD");
        HoldRest(ground, follower);
    }

    private static void HoldRest(SfoGround ground, AircraftState follower)
    {
        int restAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => follower.Phases?.CurrentPhase is HoldingInPositionPhase,
            CrossBudgetSeconds,
            null
        );
        Assert.True(restAt >= 0, $"the follow never ended: {follower.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>A second lead at spot 2, with no path yet.</summary>
    private static void SpawnAnotherLead(SfoGround ground) => SfoGroundHarness.SpawnAtSpot(ground, SecondLeader, Type, "2");

    private string? Sent(SfoGround ground, string command)
    {
        CommandResult result = ground.Engine.SendCommand(Follower, command);
        Output.WriteLine($"{Follower} <- '{command}' -> success={result.Success} msg={result.Message}");
        Assert.True(result.Success, result.Message);
        return result.Message;
    }
}
