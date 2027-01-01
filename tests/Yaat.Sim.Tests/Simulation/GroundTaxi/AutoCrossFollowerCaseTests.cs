using Xunit;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The cases round a <c>FOLLOWG</c> follower's crossing under auto-cross: the mode changing as it rolls up, its own departure bar, its
/// wait for the lead, a <c>CROSS</c> chained behind the <c>FOLLOWG</c>, and the kinds of bar the mode releases it from.
/// </summary>
public sealed class AutoCrossFollowerCaseTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    [Theory]
    [InlineData(AutoCrossRunwayMode.Off)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly)]
    public void ModeStopsCoveringShortOfTheLine_TheFollowerStopsAtTheBar(AutoCrossRunwayMode mode)
    {
        if (RollingUpToOneLeft(firmStopMakesTheLine: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SetMode(ground, mode, [new ActiveRunway("1L", ActiveRunwayUse.Both)]);

        HoldAtTheBar(ground, follower, TickToHoldAt(ground, follower, "1L"));
    }

    [Fact]
    public void OnTheOakTrailAcross28R_TheFollowerCrossesWithoutAHold()
    {
        if (FollowCornerGeometry.StartTaxiingLead(Output, AutoCrossRunwayMode.All) is not { } run)
        {
            return;
        }

        AircraftState follower = FollowCornerGeometry.AddTaxiing(
            (run.Engine, run.Layout),
            "N2FOL",
            "C172",
            (run.Chain[5], run.Chain[4]),
            "TAXI B W 30"
        );
        Assert.True(run.Engine.SendCommand("N2FOL", $"FOLLOWG {run.Lead.Callsign}").Success);
        RunwayInfo runway28R = RunwayOccupancy.AirportRunways("OAK").First(static r => r.Id.Contains("28R"));

        int onAt = SfoGroundHarness.TickUntil(
            run.Engine,
            () =>
            {
                Assert.IsNotType<HoldingShortPhase>(follower.Phases?.CurrentPhase);
                return RunwayOccupancy.IsOnPavement(follower, runway28R);
            },
            CrossBudgetSeconds,
            null
        );
        Assert.True(onAt > 0, $"never got on 28R: {follower.Phases?.CurrentPhase?.Name}");
    }

    [Fact]
    public void ModeOffWithTheNosePastTheLine_TheFollowerGoesOnAcross()
    {
        if (RollingUpToOneLeft(firmStopMakesTheLine: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        RunwayInfo oneLeft = SfoGroundHarness.Runway("1L");
        int insideAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => NoseStopInside(ground.Layout, oneLeft, follower, 0.0),
            CrossBudgetSeconds,
            null
        );
        Assert.True(insideAt >= 0, "never reached 1L's hold line");
        Assert.False(RunwayOccupancy.IsOnPavement(follower, oneLeft), "already on 1L as its nose was first seen inside the hold line");
        SetMode(ground, AutoCrossRunwayMode.Off, []);

        AssertGetsOn(ground, follower, "1L");
        FollowingPhase follow = Assert.IsType<FollowingPhase>(follower.Phases?.CurrentPhase);
        int spentAt = SfoGroundHarness.TickUntil(ground.Engine, () => follow.CrossingClearedRunways.Count == 0, CrossBudgetSeconds, null);
        Assert.True(spentAt >= 0, "the crossing was never spent");
    }

    [Fact]
    public void OwnDepartureBar_StopsTheFollowerUnderAll()
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SetMode(ground, AutoCrossRunwayMode.All, []);
        AssertGetsOnOneRight(ground, follower);
        AssertSent(ground, Leader, "CTO");

        HoldingShortPhase? hold = null;
        SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (hold = follower.Phases?.CurrentPhase as HoldingShortPhase) is not null,
            DepartureBarBudgetSeconds,
            null
        );
        Assert.NotNull(hold);
        Assert.Equal(HoldShortReason.DestinationRunway, hold.HoldShort.Reason);
        for (int second = 0; second < HeldSeconds; second++)
        {
            ground.Engine.TickOneSecond();
            Assert.Same(hold, follower.Phases?.CurrentPhase);
        }
    }

    [Fact]
    public void NoRoomPastTheParallel_TheFollowerWaitsForItsLeadAtTheBar()
    {
        if (WaitingForTheLeadAtOneRight() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower, HoldingShortPhase hold) = staged;
        HoldAtTheBar(ground, follower, hold);
        Assert.True(hold.HoldShort.IsCleared, "the wait for the lead reads as one for a crossing clearance");
        Assert.Null(TaxiRouteProgress.NextUnclearedCrossing(follower, ground.Layout));

        AssertSent(ground, Leader, "CROSS 1R 1L");
        AssertGetsOnOneRight(ground, follower);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void WaitingForTheLead_NoLongerCovered_WaitsForACrossing(bool holdShort)
    {
        if (WaitingForTheLeadAtOneRight() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower, HoldingShortPhase hold) = staged;
        if (holdShort)
        {
            AssertSent(ground, Follower, "HS 1R");
        }
        else
        {
            SetMode(ground, AutoCrossRunwayMode.Off, []);
        }

        AssertSent(ground, Leader, "CROSS 1R 1L");
        for (int second = 0; second < CrossBudgetSeconds; second++)
        {
            ground.Engine.TickOneSecond();
            Assert.Same(hold, follower.Phases?.CurrentPhase);
        }

        Assert.False(hold.IsWaitingForLead);
        Assert.False(hold.HoldShort.IsCleared);
        Assert.Equal(holdShort, TaxiRouteProgress.NextUnclearedCrossing(follower, ground.Layout) is null);
    }

    [Theory]
    [InlineData(AutoCrossRunwayMode.All, 0)]
    [InlineData(AutoCrossRunwayMode.Off, 1)]
    public void FollowGThenCross_CoveredCrossIsFoldedAway(AutoCrossRunwayMode mode, int waiting)
    {
        if (RollingOnItsTaxi(mode) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"FOLLOWG {Leader}; CROSS 1L 1R");

        Assert.Equal(waiting, follower.Queue.Blocks.Count(static block => !block.IsApplied));
    }

    [Fact]
    public void FollowGThenCrossThenHold_HoldsOnceAcross()
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"FOLLOWG {Leader}; CROSS 1L; HOLD");
        CommandBlock hold = Assert.Single(follower.Queue.Blocks, static block => !block.IsApplied);

        bool beenOnOneLeft = false;
        int heldAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
            {
                beenOnOneLeft |= RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1L"));
                return hold.IsApplied;
            },
            StageBudgetSeconds,
            null
        );
        Assert.True(heldAt >= 0, "the HOLD never fired");
        Assert.True(beenOnOneLeft, "the HOLD fired before 1L was crossed");
        Assert.False(RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1L")));
    }

    [Fact]
    public void FollowGAtTheBarAnArrivalPulledUpTo_Crosses()
    {
        if (Stage(TaxiToOneLeftBar, "1L") is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower, _) = staged;
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);
        hold.HoldShort.AwaitsTaxiClearance = true;
        SetMode(ground, AutoCrossRunwayMode.All, []);
        HoldAtTheBar(ground, follower, hold);

        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        AssertGetsOnOneRight(ground, follower);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeldByAnHs_IsNoCrossingForAiGroundToGive(bool followEndedByAHold)
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        Assert.NotNull(TaxiRouteProgress.NextUnclearedCrossing(follower, ground.Layout));
        AssertSent(ground, Follower, "HS 1R");
        AssertSent(ground, Follower, "CROSS 1L");
        TickToHoldAt(ground, follower, "1R");
        if (followEndedByAHold)
        {
            AssertSent(ground, Follower, "HOLD");
        }

        Assert.Null(TaxiRouteProgress.NextUnclearedCrossing(follower, ground.Layout));
    }

    [Theory]
    [InlineData(AutoCrossRunwayMode.Off, "", false)]
    [InlineData(AutoCrossRunwayMode.All, "1R", true)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly, "", true)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly, "28L", true)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly, "19L", false)]
    public void ATaxiRouteAndAFollow_AreJudgedAlikeAtTheSameBar(AutoCrossRunwayMode mode, string active, bool crosses)
    {
        IReadOnlyList<ActiveRunway> activeRunways = active.Length == 0 ? [] : [new ActiveRunway(active, ActiveRunwayUse.Both)];
        var bar = new HoldShortPoint
        {
            NodeId = 1,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = "01R/19L",
        };
        TaxiRouteAutoCross.Apply(new TaxiRoute { Segments = [], HoldShortPoints = [bar] }, mode, activeRunways);

        Assert.Equal(crosses, bar.IsCleared);
        Assert.Equal(crosses, FollowingPhase.IsCoveredByAutoCross(new AircraftGroundOps(), RunwayIdentifier.Parse("1R"), mode, activeRunways));
    }

    [Theory]
    [InlineData(HoldShortReason.RunwayCrossing, true)]
    [InlineData(HoldShortReason.ExplicitHoldShort, false)]
    [InlineData(HoldShortReason.DestinationRunway, false)]
    [InlineData(HoldShortReason.RouteIncomplete, false)]
    public void OnlyACrossingBar_IsOneAutoCrossReleasesAFollowerFrom(HoldShortReason reason, bool releases)
    {
        var bar = new HoldShortPoint
        {
            NodeId = 1,
            Reason = reason,
            TargetName = "01R/19L",
        };

        Assert.Equal(releases, HoldingShortPhase.CrossingBarRunway(bar) is not null);
    }

    /// <summary>
    /// The follower under auto-cross for every runway, waiting at the 1R bar for a leader held short of 1L on the far side of the merge,
    /// with no room for it to stop between the runways.
    /// </summary>
    private (SfoGround Ground, AircraftState Follower, HoldingShortPhase Hold)? WaitingForTheLeadAtOneRight()
    {
        if (StageBehind(TaxiToOneRightBar.Replace(" HS 1R", "", StringComparison.Ordinal), "1R", LeaderDownF, Type) is not { } staged)
        {
            return null;
        }

        (SfoGround ground, AircraftState follower, _) = staged;
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        SetMode(ground, AutoCrossRunwayMode.All, []);
        ground.Engine.TickOneSecond();
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);
        Assert.True(hold.IsWaitingForLead, "the follower does not wait at 1R for its leader");
        return (ground, follower, hold);
    }
}
