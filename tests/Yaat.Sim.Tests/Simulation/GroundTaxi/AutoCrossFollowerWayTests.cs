using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// An aircraft told to follow another is a follower until a new movement is cleared, whatever has happened to its follow since: an
/// <c>HS</c> of a runway is taken for the next <c>FOLLOWG</c>, whatever phase it is in and whatever taxi route its follow left behind.
/// </summary>
public sealed class AutoCrossFollowerWayTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    private static readonly RunwayIdentifier OneRight = RunwayIdentifier.Parse("1R");

    /// <summary>What happened to the follow before the hold short is given.</summary>
    public enum Since
    {
        Nothing,
        HoldShortOfEveryBar,
        HoldAtTheBar,
        HoldThenResume,
        HoldThenHeldCrossing,
        HoldThenCrossing,
        HoldThenCrossedToRest,
        LeadGoneRolling,
        LeadGoneAtRest,
        LeadGoneAtTheBar,
        GiveWay,
    }

    public static TheoryData<Since, string?, bool> Cases()
    {
        var rows = new TheoryData<Since, string?, bool>();
        foreach (Since since in Enum.GetValues<Since>())
        {
            foreach (string? ownTaxi in RoutesLeftBehind(since))
            {
                rows.Add(since, ownTaxi, false);
                rows.Add(since, ownTaxi, true);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void AnHs_IsTakenAndHoldsTheNextFollow(Since since, string? ownTaxi, bool restored)
    {
        if (StageAfter(since, ownTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = restored ? Restored(staged.Ground) : staged;
        AssertSent(ground, Follower, "HS 1R");
        Assert.True(follower.Ground.IsToldToHoldShortOf(OneRight));

        AssertTheNextFollowHolds(ground, follower);
    }

    /// <summary>A hold short carried in a CROSS that is accepted is taken as it is alone, and holds the next follow.</summary>
    [Theory]
    [InlineData(Since.HoldAtTheBar, null)]
    [InlineData(Since.HoldAtTheBar, "TAXI A")]
    [InlineData(Since.HoldAtTheBar, TaxiToOneLeftBar)]
    [InlineData(Since.HoldThenResume, null)]
    [InlineData(Since.HoldThenResume, "TAXI A")]
    [InlineData(Since.HoldThenCrossing, null)]
    [InlineData(Since.HoldShortOfEveryBar, TaxiToOneLeftBar)]
    [InlineData(Since.LeadGoneRolling, TaxiToOneLeftBar)]
    [InlineData(Since.LeadGoneAtRest, TaxiToOneLeftBar)]
    [InlineData(Since.LeadGoneAtTheBar, null)]
    [InlineData(Since.LeadGoneAtTheBar, "TAXI A")]
    [InlineData(Since.GiveWay, "TAXI A")]
    public void AnHsCarriedInACross_IsTakenAndHoldsTheNextFollow(Since since, string? ownTaxi)
    {
        if (StageAfter(since, ownTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "CROSS 1L HS 1R");
        Assert.True(follower.Ground.IsToldToHoldShortOf(OneRight));

        AssertTheNextFollowHolds(ground, follower);
    }

    /// <summary>So is one carried in a RES that is accepted: rolling on the follow, giving way, or held in the crossing.</summary>
    [Theory]
    [InlineData(Since.Nothing, null)]
    [InlineData(Since.Nothing, "TAXI A")]
    [InlineData(Since.GiveWay, "TAXI A")]
    [InlineData(Since.GiveWay, TaxiToOneLeftBar)]
    [InlineData(Since.HoldThenHeldCrossing, null)]
    public void AnHsCarriedInARes_IsTakenAndHoldsTheNextFollow(Since since, string? ownTaxi)
    {
        if (StageAfter(since, ownTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "RES HS 1R");
        Assert.True(follower.Ground.IsToldToHoldShortOf(OneRight));

        AssertTheNextFollowHolds(ground, follower);
    }

    /// <summary>A command refused for itself takes nothing of the hold short it carries.</summary>
    [Theory]
    [InlineData(Since.HoldShortOfEveryBar, null, "CROSS 1L")]
    [InlineData(Since.HoldShortOfEveryBar, "TAXI A", "CROSS 1L")]
    [InlineData(Since.HoldThenCrossing, null, "RES")]
    [InlineData(Since.HoldThenCrossedToRest, null, "RES")]
    [InlineData(Since.HoldAtTheBar, null, "RES")]
    [InlineData(Since.HoldAtTheBar, "TAXI A", "RES")]
    [InlineData(Since.HoldShortOfEveryBar, null, "RES")]
    [InlineData(Since.LeadGoneRolling, "TAXI A", "RES")]
    [InlineData(Since.LeadGoneRolling, null, "CROSS 1L")]
    [InlineData(Since.LeadGoneAtRest, null, "RES")]
    [InlineData(Since.LeadGoneAtTheBar, null, "RES")]
    public void ACommandRefusedForItself_TakesNoHsWithIt(Since since, string? ownTaxi, string command)
    {
        if (StageAfter(since, ownTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        CommandResult alone = ground.Engine.SendCommand(Follower, command);
        CommandResult carrying = ground.Engine.SendCommand(Follower, $"{command} HS 1R");
        Output.WriteLine($"{command}: '{alone.Message}'; with HS 1R: '{carrying.Message}'");

        Assert.False(alone.Success, alone.Message);
        Assert.False(carrying.Success, carrying.Message);
        Assert.Empty(follower.Ground.RunwayHoldShorts);
    }

    /// <summary>Back on its own unfinished taxi once the lead is gone, the aircraft stops at the bar its hold short names.</summary>
    [Fact]
    public void AnHsOnceBackOnItsOwnTaxi_HoldsThatTaxiToo()
    {
        if (StageAfter(Since.LeadGoneRolling, TaxiToOneLeftBar) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "HS 1R");
        SetMode(ground, AutoCrossRunwayMode.All, []);

        TickUpTo(ground, follower, () => IsHeldAt(follower, "1R") || RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1R")));
        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
    }

    /// <summary>
    /// Back on its own taxi once the lead is gone, the aircraft told at the 1L bar to hold short there stays at it through a RES, as any
    /// taxier does, and the next follow has the hold short too.
    /// </summary>
    [Theory]
    [InlineData("HS 1L")]
    [InlineData("RES HS 1L")]
    public void AnHsAtTheBarOfItsOwnTaxi_WinsOverTheRes(string holdShort)
    {
        if (StageAfter(Since.LeadGoneRolling, TaxiToOneLeftBar) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        TickUpTo(ground, follower, () => IsHeldAt(follower, "1L"));
        AssertSent(ground, Follower, holdShort);
        Assert.True(follower.Ground.IsToldToHoldShortOf(RunwayIdentifier.Parse("1L")));
        CommandResult resume = ground.Engine.SendCommand(Follower, "RES");
        for (int second = 0; second < 20; second++)
        {
            ground.Engine.TickOneSecond();
        }

        Assert.True(IsHeldAt(follower, "1L"), $"left the bar: {follower.Phases?.CurrentPhase?.Name}");
        Assert.False(resume.Success, resume.Message);
        AssertSent(ground, Follower, "CROSS 1L");
        AssertGetsOn(ground, follower, "1L");
    }

    /// <summary>Its follow ended by a HOLD at a taxiway's bar, the aircraft cleared past that bar still has nothing to resume.</summary>
    [Fact]
    public void AResAtAClearedTaxiwayBar_IsRefusedOnceTheFollowHasEnded()
    {
        if (StageAfter(Since.Nothing, "TAXI A") is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        TickUpTo(ground, follower, () => follower.Phases?.CurrentPhase is FollowingPhase { FollowRoute: not null });
        AssertSent(ground, Follower, "HS F");
        TickUpTo(ground, follower, () => follower.Phases?.CurrentPhase is HoldingShortPhase);
        AssertSent(ground, Follower, "HOLD");
        AssertSent(ground, Follower, "CROSS F");
        Assert.True(Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase).IsCrossingCleared, "the CROSS gave no clearance");

        CommandResult resume = ground.Engine.SendCommand(Follower, "RES");

        Assert.False(resume.Success, resume.Message);
        Assert.Equal("unable, request taxi instructions", resume.Message);
    }

    /// <summary>A hold short given right behind the crossing clearance, before the aircraft has rolled, takes the runway out of it.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("TAXI A")]
    public void AnHsRightBehindTheCross_TakesTheRunwayOutOfIt(string? ownTaxi)
    {
        if (StageAtTheBar(ownTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "CROSS 1L 1R");
        AssertSent(ground, Follower, "HS 1R");

        TickUpTo(ground, follower, () => IsHeldAt(follower, "1R") || RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1R")));
        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
    }

    /// <summary>A CROSS from a hold short of a taxiway is no new taxi: the hold short of another runway stands through it.</summary>
    [Fact]
    public void ACrossFromATaxiwayHold_KeepsIt()
    {
        if (StageAfter(Since.Nothing, "TAXI A") is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        TickUpTo(ground, follower, () => follower.Phases?.CurrentPhase is FollowingPhase { FollowRoute: not null });
        AssertSent(ground, Follower, "HS 1R");
        AssertSent(ground, Follower, "HS F");
        TickUpTo(ground, follower, () => follower.Phases?.CurrentPhase is HoldingShortPhase);
        AssertSent(ground, Follower, "HOLD");
        AssertSent(ground, Follower, "CROSS 1L");

        Assert.True(follower.Ground.IsToldToHoldShortOf(OneRight));
        AssertTheNextFollowHolds(ground, follower);
    }

    /// <summary>A new movement ends the follow's way: an HS is judged on the taxi route again, as for any taxi.</summary>
    [Theory]
    [InlineData("TAXI A")]
    [InlineData("TAXIAUTO 28L")]
    [InlineData("RTAXI A F1 F")]
    public void AfterANewTaxi_AnHsIsJudgedOnItsRoute(string taxi)
    {
        if (StageAfter(Since.HoldShortOfEveryBar, TaxiToOneLeftBar) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, taxi);

        Assert.Equal("No match for HS 9 in taxi route", ground.Engine.SendCommand(Follower, "HS 9").Message);
        Assert.Empty(follower.Ground.RunwayHoldShorts);
    }

    /// <summary>A FOLLOWG that fires as its turn comes names on the terminal the hold short it ended, and says nothing when it ended none.</summary>
    [Theory]
    [InlineData("HS 1R; FOLLOWG LED2", "[Executing] Follow LED2, hold short of runway 1R ended")]
    [InlineData("HS 1R; FOLLOWG LED1", null)]
    public void AFollowFiringInItsTurn_NamesWhatItEnded(string command, string? said)
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        SfoGroundHarness.SpawnAtSpot(ground, SecondLeader, Type, "2");
        List<string> terminal = [];
        ground.Engine.TerminalEntryEmitted += entry => terminal.Add(entry.Message);
        AssertSent(ground, Follower, command);
        TickUpTo(ground, follower, () => follower.Queue.Blocks.TrueForAll(static block => block.IsApplied));
        ground.Engine.TickOneSecond();

        List<string> executing = terminal.FindAll(static line => line.Contains("[Executing]", StringComparison.Ordinal));
        Assert.Equal(said is null ? [] : [said], executing);
    }

    /// <summary>
    /// The routes the follower may have had as it was told to follow. A GIVEWAY needs one.
    /// </summary>
    private static string?[] RoutesLeftBehind(Since since) =>
        since switch
        {
            Since.GiveWay => ["TAXI A", TaxiToOneLeftBar],
            _ => [null, "TAXI A", TaxiToOneLeftBar],
        };

    /// <summary>Under auto-cross for every runway, told to follow its lead again, the follower holds at 1R and stays.</summary>
    private void AssertTheNextFollowHolds(SfoGround ground, AircraftState follower)
    {
        bool fromTheBar = IsHeldAt(follower, "1L");
        ground.Engine.TickOneSecond();
        if ((follower.Phases?.CurrentPhase is CrossingRunwayPhase) && follower.Ground.IsImmobile)
        {
            AssertSent(ground, Follower, "RES");
        }

        TickUpTo(ground, follower, () => follower.Phases?.CurrentPhase is not CrossingRunwayPhase);
        SetMode(ground, AutoCrossRunwayMode.All, []);
        if (ground.Engine.FindAircraft(Leader) is null)
        {
            SpawnTheLeadAnew(ground, follower, fromTheBar);
        }

        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        TickUpTo(ground, follower, () => IsHeldAt(follower, "1R") || RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1R")));
        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1R"));
    }

    /// <summary>The lead back where the follower can come to it: on F past 1R for one that had come to 1L, else from where it first came.</summary>
    private void SpawnTheLeadAnew(SfoGround ground, AircraftState follower, bool fromTheBar)
    {
        if (fromTheBar)
        {
            SpawnAheadOnF(ground, follower, Leader);
            return;
        }

        SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1");
        AssertSent(ground, Leader, $"{LeaderDownF} CROSS 1L 1R");
    }

    private (SfoGround Ground, AircraftState Follower) Restored(SfoGround ground)
    {
        StateSnapshotDto snapshot = ground.Engine.CaptureSnapshot();
        SfoGround restored = Assert.IsType<SfoGround>(SfoGroundHarness.Build(Output, AutoCrossRunwayMode.Off));
        restored.Engine.RestoreFromSnapshot(snapshot);
        return (restored, Assert.IsType<AircraftState>(restored.Engine.FindAircraft(Follower)));
    }

    /// <summary>
    /// The follower with no auto-cross behind a lead cleared on to 28L, its follow since met by <paramref name="since"/>, and
    /// <paramref name="ownTaxi"/> the taxi it was on before, if any.
    /// </summary>
    private (SfoGround Ground, AircraftState Follower)? StageAfter(Since since, string? ownTaxi)
    {
        if (SfoGroundHarness.Build(Output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1");
        AircraftState follower = SfoGroundHarness.SpawnAtSpot(ground, Follower, Type, "3");
        AssertSent(ground, Leader, $"{LeaderDownF} CROSS 1L 1R");
        if (ownTaxi is not null)
        {
            AssertSent(ground, Follower, ownTaxi);
        }

        ground.Engine.TickOneSecond();
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        ground.Engine.TickOneSecond();
        Happen(ground, follower, since);
        return (ground, follower);
    }

    private (SfoGround Ground, AircraftState Follower)? StageAtTheBar(string? ownTaxi)
    {
        if (StageAfter(Since.Nothing, ownTaxi) is not { } staged)
        {
            return null;
        }

        TickUpTo(staged.Ground, staged.Follower, () => IsHeldAt(staged.Follower, "1L"));
        return staged;
    }

    private void Happen(SfoGround ground, AircraftState follower, Since since)
    {
        switch (since)
        {
            case Since.Nothing:
                break;
            case Since.GiveWay:
                AssertSent(ground, Follower, $"GIVEWAY {Leader}");
                break;
            case Since.HoldShortOfEveryBar:
                AssertSent(ground, Follower, "HOLD");
                TickToRest(ground, follower);
                break;
            case Since.LeadGoneRolling or Since.LeadGoneAtRest:
                ground.Engine.World.RemoveAircraft(Leader);
                ground.Engine.TickOneSecond();
                if (since == Since.LeadGoneAtRest)
                {
                    TickToRest(ground, follower);
                }

                break;
            default:
                TickUpTo(ground, follower, () => IsHeldAt(follower, "1L"));
                HappenAtTheBar(ground, follower, since);
                break;
        }
    }

    private void HappenAtTheBar(SfoGround ground, AircraftState follower, Since since)
    {
        if (since == Since.LeadGoneAtTheBar)
        {
            ground.Engine.World.RemoveAircraft(Leader);
            ground.Engine.TickOneSecond();
            return;
        }

        AssertSent(ground, Follower, "HOLD");
        if (since == Since.HoldThenResume)
        {
            Assert.False(ground.Engine.SendCommand(Follower, "RES").Success);
        }
        else if (since != Since.HoldAtTheBar)
        {
            // The CROSS of the runway it is held at ends the HOLD and lets the aircraft roll.
            AssertSent(ground, Follower, "CROSS 1L");
            if (since == Since.HoldThenHeldCrossing)
            {
                TickUpTo(ground, follower, () => follower.Phases?.CurrentPhase is CrossingRunwayPhase);
                AssertSent(ground, Follower, "HOLD");
                ground.Engine.TickOneSecond();
                return;
            }

            if (since == Since.HoldThenCrossing)
            {
                TickUpTo(ground, follower, () => RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1L")));
            }
            else
            {
                TickToRest(ground, follower);
            }
        }
    }

    /// <summary>At rest in a hold, or, back on an unfinished taxi route once its lead is gone, at that route's first bar.</summary>
    private static void TickToRest(SfoGround ground, AircraftState follower) =>
        TickUpTo(ground, follower, () => follower.Phases?.CurrentPhase is HoldingInPositionPhase or HoldingShortPhase { HoldShort.IsCleared: false });

    private static bool IsHeldAt(AircraftState follower, string runway) =>
        (follower.Phases?.CurrentPhase is HoldingShortPhase hold) && SfoGroundHarness.HoldShortMatches(hold.HoldShort, runway);

    private static void TickUpTo(SfoGround ground, AircraftState follower, Func<bool> there)
    {
        int at = SfoGroundHarness.TickUntil(ground.Engine, there, StageBudgetSeconds, null);
        Assert.True(at >= 0, $"never got there: {follower.Phases?.CurrentPhase?.Name}");
    }
}
