using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// An <c>HS</c> of a runway to a <c>FOLLOWG</c> follower is taken for any runway of the airport, whatever the follower's state and
/// whether or not the way known at that moment meets it, and the follower holds there when it comes to it.
/// </summary>
public sealed class AutoCrossFollowerHoldShortRuleTests(ITestOutputHelper output) : AutoCrossFollowerTestBase(output)
{
    /// <summary>The follower's state as the hold short is given.</summary>
    public enum State
    {
        PlannedAcrossTheRunway,
        PlannedShortOfTheRunway,
        LeadPushing,
        LeadWithNoPath,
        QueuedBehindAHold,
        QueuedBehindACrossing,
        RollingAcrossOneLeft,
        AtRestShortOfEveryBar,
        AtRestAtOneLeft,
        AtRestAtOneRight,
        AtRestOnAStaleRoute,
    }

    /// <summary>A follower in its state, and what then brings it to 1R.</summary>
    private sealed record Staged(SfoGround Ground, AircraftState Follower, Action Onward);

    public static TheoryData<State, AutoCrossRunwayMode> Cases()
    {
        var rows = new TheoryData<State, AutoCrossRunwayMode>();
        foreach (State state in Enum.GetValues<State>())
        {
            rows.Add(state, AutoCrossRunwayMode.All);
            rows.Add(state, AutoCrossRunwayMode.InactiveOnly);
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void HsOfARunwayOfTheAirport_IsTakenAndHolds(State state, AutoCrossRunwayMode mode)
    {
        if (StageIn(state, mode) is not { } staged)
        {
            return;
        }

        AssertSent(staged.Ground, Follower, "HS 1R");
        staged.Onward();

        TickUpTo(staged.Ground, staged.Follower, () => IsHeldAt(staged.Follower, "1R"));
        HoldAtTheBar(staged.Ground, staged.Follower, TickToHoldAt(staged.Ground, staged.Follower, "1R"));
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void HsOfARunwayTheAirportHasNot_IsRefused(State state, AutoCrossRunwayMode mode)
    {
        if (StageIn(state, mode) is not { } staged)
        {
            return;
        }

        CommandResult result = staged.Ground.Engine.SendCommand(Follower, "HS 9");

        Assert.False(result.Success, result.Message);
        Assert.Equal("No match for HS 9 in follow route or taxi route", result.Message);
        Assert.Empty(staged.Follower.Ground.RunwayHoldShorts);
    }

    public static TheoryData<State, string, AutoCrossRunwayMode> CarriedCases()
    {
        var rows = new TheoryData<State, string, AutoCrossRunwayMode>();
        State[] states = [State.PlannedShortOfTheRunway, State.LeadPushing, State.LeadWithNoPath, State.QueuedBehindACrossing];
        foreach (State state in states)
        {
            rows.Add(state, "RES HS 1R", AutoCrossRunwayMode.All);
            rows.Add(state, "RES HS 1R", AutoCrossRunwayMode.InactiveOnly);

            // With no way to read, the crossing of 1L is refused for its own sake (ACrossingWithNoWayToReadItOn_IsRefusedForItself).
            if (state == State.PlannedShortOfTheRunway)
            {
                rows.Add(state, "CROSS 1L HS 1R", AutoCrossRunwayMode.All);
                rows.Add(state, "CROSS 1L HS 1R", AutoCrossRunwayMode.InactiveOnly);
            }
        }

        return rows;
    }

    /// <summary>The crossing, not the hold short it carries, is what no route can be read for: the whole command is refused.</summary>
    [Theory]
    [InlineData(State.LeadPushing, "No hold-short for 1L in taxi route")]
    [InlineData(State.LeadWithNoPath, "unable, runway 1L is not on the route following LED1")]
    [InlineData(State.QueuedBehindACrossing, "No taxi route assigned")]
    public void ACrossingWithNoWayToReadItOn_IsRefusedForItself(State state, string refusal)
    {
        if (StageIn(state, AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        Assert.Equal(refusal, staged.Ground.Engine.SendCommand(Follower, "CROSS 1L").Message);
        Assert.Equal(refusal, staged.Ground.Engine.SendCommand(Follower, "CROSS 1L HS 1R").Message);
        Assert.Empty(staged.Follower.Ground.RunwayHoldShorts);
    }

    [Theory]
    [MemberData(nameof(CarriedCases))]
    public void AnHsCarriedInAnotherCommand_IsTakenAndHolds(State state, string command, AutoCrossRunwayMode mode)
    {
        if (StageIn(state, mode) is not { } staged)
        {
            return;
        }

        AssertSent(staged.Ground, Follower, command);
        staged.Onward();

        TickUpTo(staged.Ground, staged.Follower, () => IsHeldAt(staged.Follower, "1R"));
        HoldAtTheBar(staged.Ground, staged.Follower, TickToHoldAt(staged.Ground, staged.Follower, "1R"));
    }

    [Theory]
    [InlineData(AutoCrossRunwayMode.All)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly)]
    public void HsWithTheNoseOverTheLine_IsTooLate(AutoCrossRunwayMode mode)
    {
        if (RollingWithNoTaxiRoute(mode) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        TickUpTo(ground, follower, () => RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1R")));
        CommandResult result = ground.Engine.SendCommand(Follower, "HS 1R");

        Assert.False(result.Success, result.Message);
        Assert.Equal("Already entered RWY 1R; use HOLD or issue a new TAXI", result.Message);
    }

    /// <summary>An aircraft held on a taxi route of its own, never a follower, is still answered on that route.</summary>
    [Fact]
    public void HsOffItsOwnTaxiRoute_IsRefused()
    {
        if (RollingOnItsTaxi(AutoCrossRunwayMode.All) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "HOLD");
        CommandResult off = ground.Engine.SendCommand(Follower, "HS 9");

        Assert.False(off.Success, off.Message);
        Assert.Equal("No match for HS 9 in taxi route", off.Message);
        Assert.Empty(follower.Ground.RunwayHoldShorts);
    }

    private Staged? StageIn(State state, AutoCrossRunwayMode mode) =>
        state switch
        {
            State.PlannedAcrossTheRunway => PlannedAcross(mode),
            State.PlannedShortOfTheRunway => PlannedShort(mode),
            State.LeadPushing => BehindAPush(mode),
            State.LeadWithNoPath => BehindALeadWithNoPath(mode),
            State.QueuedBehindAHold => HeldAtOneLeft(mode, stillFollowing: true),
            State.QueuedBehindACrossing => CrossingBehindALeadWithNoWay(mode),
            State.RollingAcrossOneLeft => AcrossOneLeft(mode),
            State.AtRestShortOfEveryBar => AtRest(mode, ownTaxi: null),
            State.AtRestAtOneLeft => HeldAtOneLeft(mode, stillFollowing: false),
            State.AtRestAtOneRight => AtRestAtTheSecondBar(mode),
            State.AtRestOnAStaleRoute => AtRest(mode, "TAXI A"),
            _ => throw new InvalidOperationException($"no staging for {state}"),
        };

    private (SfoGround Ground, AircraftState Leader, AircraftState Follower)? Spawn(AutoCrossRunwayMode mode)
    {
        if (SfoGroundHarness.Build(Output, mode) is not { } ground)
        {
            return null;
        }

        return (ground, SfoGroundHarness.SpawnAtSpot(ground, Leader, Type, "1"), SfoGroundHarness.SpawnAtSpot(ground, Follower, Type, "3"));
    }

    private Staged? PlannedAcross(AutoCrossRunwayMode mode)
    {
        if (Spawn(mode) is not { } at)
        {
            return null;
        }

        AssertSent(at.Ground, Leader, LeaderDownF);
        AssertSent(at.Ground, Follower, $"FOLLOWG {Leader}");
        Assert.True(TickToThePlan(at.Ground, at.Follower), "the way planned does not meet 1R");
        return new Staged(at.Ground, at.Follower, static () => { });
    }

    /// <summary>The follower of a lead at rest between 1L and 1R with no route, its way planned across 1L alone.</summary>
    private Staged? PlannedShort(AutoCrossRunwayMode mode)
    {
        if (SfoGroundHarness.Build(Output, mode) is not { } ground)
        {
            return null;
        }

        AircraftState follower = SfoGroundHarness.SpawnAtSpot(ground, Follower, Type, "3");
        RunwayInfo oneLeft = SfoGroundHarness.Runway("1L");
        GroundNode between = ground
            .Layout.Nodes.Values.Where(node =>
                (node.Type == GroundNodeType.RunwayHoldShort)
                && (node.RunwayId is { } id)
                && id.Overlaps(oneLeft.Id)
                && (SfoGroundHarness.DistanceToTaxiwayFt(ground.Layout, "F", node.Position) < 1.0)
            )
            .MaxBy(node => GeoMath.DistanceNm(node.Position, follower.Position))!;
        var ahead = new TrueHeading(GeoMath.BearingTo(follower.Position, between.Position));
        SfoGroundHarness.SpawnAt(ground, Leader, Type, (between, ahead), new HoldingInPositionPhase());
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        Assert.False(TickToThePlan(ground, follower), "the way planned meets 1R");
        return new Staged(
            ground,
            follower,
            () =>
            {
                TickUpTo(ground, follower, () => follower.GroundSpeed > SfoGroundHarness.StationarySpeedKts);
                TickUpTo(ground, follower, () => follower.GroundSpeed < SfoGroundHarness.StationarySpeedKts);
                AssertSent(ground, Leader, "TAXI F RWY 28L");
            }
        );
    }

    /// <summary>Ticks until the follow has planned its route; whether that meets 1R.</summary>
    private static bool TickToThePlan(SfoGround ground, AircraftState follower)
    {
        int plannedAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => follower.Phases?.CurrentPhase is FollowingPhase { FollowRoute: not null },
            StageBudgetSeconds,
            null
        );
        Assert.True(plannedAt >= 0, "the follow never planned a route");
        TaxiRoute route = Assert.IsType<TaxiRoute>(Assert.IsType<FollowingPhase>(follower.Phases?.CurrentPhase).FollowRoute);
        return FollowRoutePlanner.PathCrossesRunway([.. route.Segments.Select(static segment => segment.Edge)], RunwayIdentifier.Parse("1R"));
    }

    /// <summary>The follower, on a taxi of its own that ends on A, told to follow a lead that is still pushing back.</summary>
    private Staged? BehindAPush(AutoCrossRunwayMode mode)
    {
        if (SfoGroundHarness.Build(Output, mode) is not { } ground)
        {
            return null;
        }

        AircraftState leader = SfoGroundHarness.SpawnParked(ground, Leader, Type, "B12");
        AircraftState follower = SfoGroundHarness.SpawnAtSpot(ground, Follower, Type, "3");
        AssertSent(ground, Leader, "PUSH");
        AssertSent(ground, Follower, "TAXI A");
        ground.Engine.TickOneSecond();
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        Assert.IsType<PushbackPhase>(leader.Phases?.CurrentPhase);
        return new Staged(
            ground,
            follower,
            () =>
            {
                int pushedAt = SfoGroundHarness.TickUntil(
                    ground.Engine,
                    () => leader.Phases?.CurrentPhase is HoldingAfterPushbackPhase,
                    StageBudgetSeconds,
                    null
                );
                Assert.True(pushedAt >= 0, $"the push never ended: {leader.Phases?.CurrentPhase?.Name}");
                AssertSent(ground, Leader, LeaderDownF);
            }
        );
    }

    private Staged? BehindALeadWithNoPath(AutoCrossRunwayMode mode)
    {
        if (Spawn(mode) is not { } at)
        {
            return null;
        }

        AssertSent(at.Ground, Follower, $"FOLLOWG {Leader}");
        at.Ground.Engine.TickOneSecond();
        return new Staged(at.Ground, at.Follower, () => AssertSent(at.Ground, Leader, LeaderDownF));
    }

    /// <summary>The follower with no taxi route, its lead cleared on ahead, held at 1L with no auto-cross.</summary>
    private (SfoGround Ground, AircraftState Follower)? HeldWithNoRoute(string bar)
    {
        if (RollingWithNoTaxiRoute(AutoCrossRunwayMode.Off) is not { } staged)
        {
            return null;
        }

        AssertSent(staged.Ground, Leader, "CROSS 1L 1R");
        TickUpTo(staged.Ground, staged.Follower, () => IsHeldAt(staged.Follower, "1L"));
        if (bar == "1R")
        {
            AssertSent(staged.Ground, Follower, "CROSS 1L");
            TickToHoldAt(staged.Ground, staged.Follower, "1R");
        }

        return staged;
    }

    private static bool IsHeldAt(AircraftState follower, string runway) =>
        (follower.Phases?.CurrentPhase is HoldingShortPhase hold) && SfoGroundHarness.HoldShortMatches(hold.HoldShort, runway);

    /// <summary>Ticks as long as the whole taxi from the spot takes, failing when <paramref name="there"/> never comes true.</summary>
    private static void TickUpTo(SfoGround ground, AircraftState follower, Func<bool> there)
    {
        int at = SfoGroundHarness.TickUntil(ground.Engine, there, StageBudgetSeconds, null);
        Assert.True(at >= 0, $"never got there: {follower.Phases?.CurrentPhase?.Name}");
    }

    private Staged? HeldAtOneLeft(AutoCrossRunwayMode mode, bool stillFollowing)
    {
        if (HeldWithNoRoute("1L") is not { } at)
        {
            return null;
        }

        if (!stillFollowing)
        {
            AssertSent(at.Ground, Follower, "HOLD");
        }

        return new Staged(at.Ground, at.Follower, () => FollowUnder(mode, at.Ground, !stillFollowing));
    }

    private Staged? AtRestAtTheSecondBar(AutoCrossRunwayMode mode)
    {
        if (HeldWithNoRoute("1R") is not { } at)
        {
            return null;
        }

        AssertSent(at.Ground, Follower, "HOLD");
        return new Staged(at.Ground, at.Follower, () => FollowUnder(mode, at.Ground, tellToFollow: true));
    }

    private void FollowUnder(AutoCrossRunwayMode mode, SfoGround ground, bool tellToFollow)
    {
        SetMode(ground, mode, []);
        if (tellToFollow)
        {
            AssertSent(ground, Follower, $"FOLLOWG {Leader}");
        }
    }

    /// <summary>The follower crossing 1L behind a lead told to hold between 1L and 1R, which then has neither a follow nor a route.</summary>
    private Staged? CrossingBehindALeadWithNoWay(AutoCrossRunwayMode mode)
    {
        if (HeldWithNoRoute("1L") is not { } at)
        {
            return null;
        }

        AircraftState leader = Assert.IsType<AircraftState>(at.Ground.Engine.FindAircraft(Leader));
        leader.Ground.AssignedTaxiRoute = null;
        leader.Phases!.ReplaceUpcoming([new HoldingInPositionPhase()]);
        leader.Phases.AdvanceToNext(CommandDispatcher.BuildMinimalContext(leader, ActiveRunways.Empty, at.Ground.Layout));
        AssertSent(at.Ground, Follower, "CROSS 1L");
        int crossingAt = SfoGroundHarness.TickUntil(
            at.Ground.Engine,
            () => at.Follower.Phases?.CurrentPhase is CrossingRunwayPhase,
            CrossBudgetSeconds,
            null
        );
        Assert.True(crossingAt >= 0, $"never crossed 1L: {at.Follower.Phases?.CurrentPhase?.Name}");
        Assert.Null(at.Follower.Ground.AssignedTaxiRoute);
        return new Staged(
            at.Ground,
            at.Follower,
            () =>
            {
                AssertSent(at.Ground, Leader, "TAXI F RWY 28L");
                SetMode(at.Ground, mode, []);
            }
        );
    }

    private Staged? AcrossOneLeft(AutoCrossRunwayMode mode)
    {
        if (RollingWithNoTaxiRoute(mode) is not { } at)
        {
            return null;
        }

        TickUpTo(at.Ground, at.Follower, () => RunwayOccupancy.IsOnPavement(at.Follower, SfoGroundHarness.Runway("1L")));
        return new Staged(at.Ground, at.Follower, static () => { });
    }

    /// <summary>
    /// The follower at rest after a HOLD short of every runway, with no taxi route or, given <paramref name="ownTaxi"/>, the stale one
    /// its follow left.
    /// </summary>
    private Staged? AtRest(AutoCrossRunwayMode mode, string? ownTaxi)
    {
        if (Spawn(mode) is not { } at)
        {
            return null;
        }

        AssertSent(at.Ground, Leader, LeaderDownF);
        if (ownTaxi is not null)
        {
            AssertSent(at.Ground, Follower, ownTaxi);
        }

        AssertSent(at.Ground, Follower, $"FOLLOWG {Leader}");
        at.Ground.Engine.TickOneSecond();
        AssertSent(at.Ground, Follower, "HOLD");
        int restAt = SfoGroundHarness.TickUntil(
            at.Ground.Engine,
            () => at.Follower.Phases?.CurrentPhase is HoldingInPositionPhase,
            CrossBudgetSeconds,
            null
        );
        Assert.True(restAt >= 0, $"the follow never ended: {at.Follower.Phases?.CurrentPhase?.Name}");
        Assert.Equal(ownTaxi is null, at.Follower.Ground.AssignedTaxiRoute is null);
        return new Staged(at.Ground, at.Follower, () => AssertSent(at.Ground, Follower, $"FOLLOWG {Leader}"));
    }
}
