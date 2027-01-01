using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// <c>CROSS</c> at the 1L bar to an aircraft whose <c>FOLLOWG</c> a <c>HOLD</c> has ended: it goes on along F1 to the next parallel
/// runway, 1R, or across it, as the pull-up after a landing does.
/// </summary>
public sealed class CrossOnwardAfterHoldTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    private const string RequestTaxi = "unable, request taxi instructions";

    /// <summary>How far (ft) before the 1L bar, past F1's junction with B, the follower's lead is swapped for one behind it.</summary>
    private const double SwapLeadAtFt = 150.0;

    /// <summary>How the clearance across 1L stands when the HOLD ends the follow at its bar.</summary>
    public enum Bar
    {
        NotCleared,
        ReachedCleared,
        CrossingQueued,
    }

    /// <summary>Where the command leaves the aircraft.</summary>
    public enum End
    {
        PastOneLeft,
        ShortOfOneRight,
        PastOneRight,
        Refused,
    }

    public static TheoryData<Bar, string, bool, End> Cases()
    {
        (string Command, bool PullsUp, End End)[] cells =
        [
            ("CROSS 1L", false, End.PastOneLeft),
            ("CROSS 1L", true, End.ShortOfOneRight),
            ("CROSS 1L HS 1R", false, End.ShortOfOneRight),
            ("CROSS 1L HS 1R", true, End.ShortOfOneRight),
            ("CROSS 1L 1R", false, End.PastOneRight),
            ("CROSS 1L 1R", true, End.PastOneRight),
            ("CROSS 1L 28L", false, End.Refused),
            ("CROSS 1L 28L", true, End.Refused),
        ];
        var rows = new TheoryData<Bar, string, bool, End>();
        foreach (Bar bar in Enum.GetValues<Bar>())
        {
            rows.Add(bar, "CROSS", false, End.PastOneLeft);
            rows.Add(bar, "CROSS", true, End.ShortOfOneRight);
            foreach ((string command, bool pullsUp, End end) in cells)
            {
                rows.Add(bar, command, pullsUp, end);
                rows.Add(bar, $"RES {command}", pullsUp, end);
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ACrossOnceTheFollowHasEnded_GoesAsFarAsItSays(Bar bar, string command, bool pullsUp, End end)
    {
        if (EndedAt(bar, pullsUp) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        if (end == End.Refused)
        {
            AssertRefusedUntouched(ground, follower, command);
            return;
        }

        AssertSent(ground, Follower, command);
        Assert.Null(follower.Ground.Hold);
        Assert.Single(Upcoming(follower).OfType<CrossingRunwayPhase>());
        AssertGetsOn(ground, follower, "1L");
        switch (end)
        {
            case End.PastOneLeft:
                AssertRestsPast(ground, follower, "1L", RequestTaxi);
                break;
            case End.ShortOfOneRight:
                AssertHoldsShortOfOneRight(ground, follower);
                break;
            default:
                AssertGetsOn(ground, follower, "1R");
                AssertRestsPast(ground, follower, "1R", "Aircraft is not held");
                break;
        }
    }

    /// <summary>At the 1R bar it is an ordinary taxier held at a crossing: a RES or a CROSS clears it across.</summary>
    [Theory]
    [InlineData("CROSS 1L", true, "RES")]
    [InlineData("CROSS 1L", true, "CROSS 1R")]
    [InlineData("CROSS 1L HS 1R", false, "RES")]
    [InlineData("CROSS 1L HS 1R", false, "CROSS 1R")]
    public void AReleaseAtOneRight_CrossesIt(string command, bool pullsUp, string release)
    {
        if (HeldAtOneRight(Bar.CrossingQueued, command, pullsUp) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, release);
        AssertGetsOn(ground, follower, "1R");
        AssertRestsPast(ground, follower, "1R", "Aircraft is not held");
    }

    /// <summary>
    /// What an AI ground controller may clear ahead of the aircraft while it rolls up to 1R: that crossing, but not against the
    /// controller's own hold short of it.
    /// </summary>
    [Theory]
    [InlineData("CROSS 1L", true, true)]
    [InlineData("CROSS 1L HS 1R", false, false)]
    [InlineData("CROSS 1L HS 1R", true, false)]
    public void RollingUpToOneRight_ItsCrossingIsPendingUnlessToldToHoldShort(string command, bool pullsUp, bool pending)
    {
        if (EndedAt(Bar.NotCleared, pullsUp) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, command);
        TickToTaxiBetweenTheRunways(ground, follower);

        PendingHoldShort? next = TaxiRouteProgress.NextUnclearedCrossing(follower, ground.Layout);
        Assert.Equal(pending ? BarsOnF1(ground, "1R")[0].Id : null, next?.Point.NodeId);
    }

    /// <summary>Told to hold short of 1R on its follow, then HOLD at that bar: the crossing given last counts.</summary>
    [Theory]
    [InlineData("CROSS 1R")]
    [InlineData("RES CROSS 1R")]
    public void ACrossOfTheRunwayToldToHoldShortOf_CrossesIt(string command)
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        AssertSent(ground, Follower, "HS 1R");
        TickToHoldAt(ground, follower, "1R");
        AssertSent(ground, Follower, "HOLD");
        ground.Engine.TickOneSecond();
        AssertSent(ground, Follower, command);

        AssertGetsOn(ground, follower, "1R");
        AssertRestsPast(ground, follower, "1R", RequestTaxi);
    }

    [Fact]
    public void AnHsAtOneRight_HoldsThroughARes()
    {
        if (HeldAtOneRight(Bar.NotCleared, "CROSS 1L", pullsUp: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "HS 1R");
        Assert.False(ground.Engine.SendCommand(Follower, "RES").Success, "the RES released the hold short");
        AssertHoldsShortOfOneRight(ground, follower);

        AssertSent(ground, Follower, "CROSS 1R");
        AssertGetsOn(ground, follower, "1R");
    }

    /// <summary>Auto-cross switched on leaves it at the bar, as it leaves an arrival at its pull-up bar.</summary>
    [Fact]
    public void AutoCrossSwitchedOnAtOneRight_LeavesItThere()
    {
        if (HeldAtOneRight(Bar.NotCleared, "CROSS 1L", pullsUp: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        SetMode(ground, AutoCrossRunwayMode.All, []);
        AssertHoldsShortOfOneRight(ground, follower);
    }

    [Fact]
    public void RestoredBetweenTheRunways_EndsAtTheSamePlace()
    {
        if (EndedAt(Bar.NotCleared, pullsUp: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "CROSS 1L");
        TickToTaxiBetweenTheRunways(ground, follower);

        AssertRestoredGoesOnAsTheOriginal(ground, follower);
        Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);
        AssertHoldsShortOfOneRight(ground, follower);
    }

    [Theory]
    [InlineData("CROSS 1L 1R")]
    [InlineData("RES CROSS 1L 1R")]
    public void BothRunwaysCleared_AreBothReadBack(string command)
    {
        if (EndedAt(Bar.NotCleared, pullsUp: false) is not { } staged)
        {
            return;
        }

        CommandResult result = staged.Ground.Engine.SendCommand(Follower, command);

        Assert.True(result.Success, result.Message);
        Assert.Contains("1L", result.Message, StringComparison.Ordinal);
        Assert.Contains("1R", result.Message, StringComparison.Ordinal);
        string spoken = Assert.IsType<HandlerReadback>(result.PilotReadback).Speech.Tts;
        Assert.Contains("one left", spoken, StringComparison.Ordinal);
        Assert.Contains("one right", spoken, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(Bar.NotCleared, "CROSS 1L EXP")]
    [InlineData(Bar.CrossingQueued, "CROSS 1L EXP")]
    [InlineData(Bar.CrossingQueued, "CROSS 1L 1R EXP")]
    public void AnExpedite_StaysOnTheCrossing(Bar bar, string command)
    {
        if (EndedAt(bar, pullsUp: true) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, command);

        Assert.True(Assert.Single(Upcoming(follower).OfType<CrossingRunwayPhase>()).IsExpedited);
        Assert.IsType<TaxiingPhase>(Upcoming(follower)[^1]);
    }

    private static void TickToTaxiBetweenTheRunways(SfoGround ground, AircraftState follower)
    {
        AssertGetsOn(ground, follower, "1L");
        int between = SfoGroundHarness.TickUntil(ground.Engine, () => follower.Phases?.CurrentPhase is TaxiingPhase, CrossBudgetSeconds, null);
        Assert.True(between >= 0, $"never taxied on past 1L: {follower.Phases?.CurrentPhase?.Name}");
    }

    private (SfoGround Ground, AircraftState Follower)? HeldAtOneRight(Bar bar, string command, bool pullsUp)
    {
        if (EndedAt(bar, pullsUp) is not { } staged)
        {
            return null;
        }

        AssertSent(staged.Ground, Follower, command);
        AssertGetsOn(staged.Ground, staged.Follower, "1L");
        TickToHoldAt(staged.Ground, staged.Follower, "1R");
        return staged;
    }

    /// <summary>The follower at the 1L bar, its follow ended there by a HOLD.</summary>
    private (SfoGround Ground, AircraftState Follower)? EndedAt(Bar bar, bool pullsUp)
    {
        (SfoGround Ground, AircraftState Follower)? staged = bar switch
        {
            Bar.NotCleared => HeldBehindTheLead(),
            Bar.ReachedCleared => ReachedOneLeftCleared(),
            Bar.CrossingQueued => ClearedBehindANewLead(),
            _ => throw new InvalidOperationException($"no staging for {bar}"),
        };
        if (staged is not { } at)
        {
            return null;
        }

        at.Ground.Engine.Scenario!.AutoPullUpToParallel = pullsUp;
        AssertSent(at.Ground, Follower, "HOLD");
        at.Ground.Engine.TickOneSecond();
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(at.Follower.Phases?.CurrentPhase);
        Assert.Equal(bar != Bar.NotCleared, hold.HoldShort.IsCleared);
        Assert.Equal(bar == Bar.CrossingQueued, Upcoming(at.Follower).Exists(static phase => phase is CrossingRunwayPhase));
        return at;
    }

    private (SfoGround Ground, AircraftState Follower)? ClearedBehindANewLead()
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return null;
        }

        (SfoGround ground, _) = staged;
        ground.Engine.World.RemoveAircraft(Leader);
        ground.Engine.TickOneSecond();
        SpawnLeadFarBehind(ground);
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        AssertSent(ground, Follower, "CROSS 1L");
        ground.Engine.TickOneSecond();
        return staged;
    }

    /// <summary>
    /// The follower cleared across 1L on its follow up F1, its lead gone short of the bar and the next one still far behind: it waits
    /// there for that lead with no crossing queued.
    /// </summary>
    private (SfoGround Ground, AircraftState Follower)? ReachedOneLeftCleared()
    {
        if (SfoGroundHarness.Build(Output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        AircraftState leader = SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "3");
        AssertSent(ground, Leader, $"{TaxiToOneLeftBar} CROSS 1L");
        TickToHoldAt(ground, leader, "1R");
        AircraftState follower = SfoGroundHarness.SpawnAtSpot(ground, Follower, Type, "3");
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        AssertSent(ground, Follower, "CROSS 1L");
        LatLon bar = BarsOnF1(ground, "1L")[0].Position;
        int nearAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (GeoMath.DistanceNm(follower.Position, bar) * GeoMath.FeetPerNm) < SwapLeadAtFt,
            StageBudgetSeconds,
            null
        );
        Assert.True(nearAt >= 0, $"never came up to 1L: {follower.Phases?.CurrentPhase?.Name}");
        ground.Engine.World.RemoveAircraft(Leader);
        SpawnLeadFarBehind(ground);
        int heldAt = SfoGroundHarness.TickUntil(ground.Engine, () => follower.Phases?.CurrentPhase is HoldingShortPhase, CrossBudgetSeconds, null);
        Assert.True(heldAt >= 0, $"never waited at 1L: {follower.Phases?.CurrentPhase?.Name}");
        return (ground, follower);
    }

    private void SpawnLeadFarBehind(SfoGround ground)
    {
        SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1");
        AssertSent(ground, Leader, $"{LeaderDownF} CROSS 1L 1R");
    }

    private void AssertRefusedUntouched(SfoGround ground, AircraftState follower, string command)
    {
        List<Phase> phases = [.. follower.Phases!.Phases];
        TaxiRoute? route = follower.Ground.AssignedTaxiRoute;
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(follower.Phases.CurrentPhase);
        bool cleared = hold.HoldShort.IsCleared;
        CommandResult result = ground.Engine.SendCommand(Follower, command);
        Output.WriteLine($"{command} -> {result.Success} {result.Message}");

        Assert.False(result.Success, $"'{command}' was taken: {result.Message}");
        Assert.Equal(RequestTaxi, result.Message);
        Assert.Equal(phases, follower.Phases.Phases);
        Assert.Same(hold, follower.Phases.CurrentPhase);
        Assert.Same(route, follower.Ground.AssignedTaxiRoute);
        Assert.Equal(cleared, hold.HoldShort.IsCleared);
        Assert.Equal(HoldKind.HoldPosition, follower.Ground.Hold?.Kind);
    }

    /// <summary>At rest at 1R's near bar on F1, not cleared, and still there seconds later.</summary>
    private static void AssertHoldsShortOfOneRight(SfoGround ground, AircraftState follower)
    {
        HoldingShortPhase hold = TickToHoldAt(ground, follower, "1R");
        for (int second = 0; second < HeldSeconds; second++)
        {
            ground.Engine.TickOneSecond();
        }

        Assert.Same(hold, follower.Phases?.CurrentPhase);
        Assert.Equal(BarsOnF1(ground, "1R")[0].Id, hold.HoldShort.NodeId);
        Assert.False(hold.HoldShort.IsCleared, "1R's bar reads as cleared");
        Assert.True(follower.GroundSpeed < SfoGroundHarness.StationarySpeedKts, $"rolling at {follower.GroundSpeed:F1} kt");
        Assert.False(RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1R")), "at rest on 1R");
    }

    /// <summary>At rest off <paramref name="runway"/> and short of any other, where a RES is answered <paramref name="resAnswer"/>.</summary>
    private static void AssertRestsPast(SfoGround ground, AircraftState follower, string runway, string resAnswer)
    {
        int restAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (follower.Phases?.CurrentPhase is HoldingInPositionPhase) && (follower.GroundSpeed < SfoGroundHarness.StationarySpeedKts),
            CrossBudgetSeconds,
            null
        );
        Assert.True(restAt >= 0, $"never at rest past {runway}: {follower.Phases?.CurrentPhase?.Name}");
        List<GroundNode> bars =
        [
            .. TestLayoutNodes.RunwayHoldShortsOnTaxiway(ground.Layout, runway, "F"),
            .. TestLayoutNodes.RunwayHoldShortsOnTaxiway(ground.Layout, runway, "F1"),
        ];
        GroundNode farBar = bars.MinBy(bar => GeoMath.DistanceNm(bar.Position, follower.Position))!;
        Assert.True(FollowingPhase.IsClearPastBar(follower, SfoGroundHarness.Runway(runway), farBar), $"not clear past {runway}'s far bar");
        Assert.False(RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1R")), "at rest on 1R");
        CommandResult resumed = ground.Engine.SendCommand(Follower, "RES");
        Assert.False(resumed.Success, resumed.Message);
        Assert.Equal(resAnswer, resumed.Message);
    }

    /// <summary>The two bars of <paramref name="runway"/> on F1, where the follower stands, in the order it meets them from A.</summary>
    private static List<GroundNode> BarsOnF1(SfoGround ground, string runway)
    {
        GroundNode other = TestLayoutNodes.RunwayHoldShortsOnTaxiway(ground.Layout, runway == "1R" ? "1L" : "1R", "F1")[0];
        List<GroundNode> bars = TestLayoutNodes.RunwayHoldShortsOnTaxiway(ground.Layout, runway, "F1");
        Assert.Equal(2, bars.Count);
        IOrderedEnumerable<GroundNode> nearestFirst = bars.OrderBy(bar => GeoMath.DistanceNm(bar.Position, other.Position));
        return runway == "1R" ? [.. nearestFirst] : [.. nearestFirst.Reverse()];
    }

    private static List<Phase> Upcoming(AircraftState aircraft) => [.. aircraft.Phases!.Phases.Skip(aircraft.Phases.CurrentIndex + 1)];
}
