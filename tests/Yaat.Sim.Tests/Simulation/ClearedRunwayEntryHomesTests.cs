using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Simulation.SimulatedTowerCancelsCrossingTests;
using static Yaat.Sim.Tests.Simulation.SimulatedTowerTaxiBackTests;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// Wherever an aircraft's state keeps a clearance across or onto 28R, the pilot who gave up his takeoff there is not ordered off ahead of it, and
/// the student on Ground is asked to take it back.
/// </summary>
[Collection("NavDbMutator")]
public class ClearedRunwayEntryHomesTests
{
    private const string Pilot = "SWA200";
    private const string Other = "SWA300";
    private const string Third = "SWA400";
    private const string Across = "crossing of";
    private const string Onto = "clearance onto";

    public ClearedRunwayEntryHomesTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void ATaxiGivenAtTheBar_IsWaitedFor_WhileItStandsThere()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        TaxiesFromItsBarAndIsHeld(room);
        ReadyIn(room, 1);
        AssertWaits(room, Across, "E", 60);

        AssertTakenBackBy(room, "HS 28R");
        room.Send(Other, "RES");
        AssertHoldsShortAndGoesAfterHim(room);
        Assert.Equal(1, TimesAsked(room));
    }

    /// <summary>A student alone in the room gives the crossing himself: a taxi without it clears nothing to wait for.</summary>
    [Fact]
    public void ATaxiGivenAtTheBarWithoutACross_ClearsNoEntry()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        room.Send(Other, "TAXI E 19R");
        Assert.Empty(Entries(room));

        room.Engine.TickOneSecond();
        Assert.Empty(Entries(room));
    }

    [Fact]
    public void ATaxiGivenAtTheBar_IsWaitedFor_UntilItIsAcross()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        ReadyIn(room, 1);
        room.Send(Other, "CROSS 28R, TAXIAUTO 19R");

        AssertOrderedOnceItIsAcross(room);
    }

    [Theory]
    [InlineData("TAXI E 19R CROSS 28R", true)]
    [InlineData("RTAXI E CROSS 28R", true)]
    [InlineData("RES CROSS 28R", true)]
    [InlineData("FOLLOWG SWA400", false)]
    public void WhatMovesItFromTheBar_IsWaitedFor_BeforeThePilotActsOnIt_ButNotAskedAbout(string command, bool crosses)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        LeadStandsAcross(room);
        ReadyIn(room, 1);
        SetRunDelay(room, 20);
        room.Send(Other, command);

        AssertWaitsInSilence(room, 15);
        if (crosses)
        {
            AssertOrderedOnceItIsAcross(room);
            return;
        }

        // The follow is taken up behind the hold, so nothing is cleared once he has acted.
        Assert.True(TickUntil(room, () => IsOrdered(room), 10), State(room));
        Assert.Equal(0, room.TimesSaid(Other, "Cancel"));
        AssertHeGetsOff(room);
    }

    [Theory]
    [InlineData("CROSS 28R")]
    [InlineData("CROSS")]
    [InlineData("TAXIAUTO 19R")]
    public void OneStoppedAfterItsExitBesideTheRunway_IsWaitedFor_BeforeThePilotActs_ButNotAskedAbout(string command)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldsAfterItsExitAtL(room);
        ReadyIn(room, 1);
        SetRunDelay(room, 20);
        room.Send(Other, command);

        AssertWaitsInSilence(room, 15);
        if (command.StartsWith("TAXI", StringComparison.Ordinal))
        {
            Assert.True(TickUntil(room, () => IsOrdered(room), 200), State(room));
            AssertHeGetsOff(room);
            return;
        }

        AssertOrderedOnceItIsAcross(room);
    }

    [Theory]
    [InlineData("LUAW 28R")]
    [InlineData("CTO 28R")]
    public void ALineUpOrTakeoffClearanceAtACrossingBar_IsAskedAboutAsAnEntry(string command)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        ReadyIn(room, 1);
        SetRunDelay(room, 20);
        room.Send(Other, command);
        AssertWaits(room, Onto, "E", 15);

        HoldsShortBeforeItReactsToTheCrossing(room);
        Assert.Empty(Entries(room));
        AssertOrderedWithinTwoSeconds(room);
        AssertHoldsShortAndGoesAfterHim(room);
        Assert.Equal(1, TimesAsked(room));
    }

    [Fact]
    public void ABareCrossingGivenOnTheTaxi_IsAskedAboutAtOnce_WhenHisRunwayIsTheNext()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrosserBefore28R(room, 9);
        ReadyIn(room, 1);
        SetRunDelay(room, 20);
        room.Send(Other, "CROSS");
        AssertWaits(room, Across, "E", 5);

        AssertOrderedOnceItIsAcross(room);
        Assert.Equal(1, TimesAsked(room));
    }

    [Theory]
    [InlineData("WAIT 90 CROSS 28R", Across)]
    [InlineData("WAIT 90 LUAW 28R", Onto)]
    [InlineData("WAIT 90 CROSS", Across)]
    [InlineData("BEHIND SWA400 TAXI E 19R CROSS 28R", Across)]
    public void AClearanceOnACondition_IsWaitedFor_UntilTheConditionIsDeleted(string command, string kind)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        room.HoldShortAt(Third, "1R", room.Bar("1R", 0));
        ReadyIn(room, 1);
        room.Send(Other, command);
        AssertWaits(room, kind, "E", 60);

        AssertTakenBackBy(room, "DELCOND");
        AssertHoldsShortAndGoesAfterHim(room);
        Assert.Equal(1, TimesAsked(room));
    }

    /// <summary>The route it is on crosses at E; the one it is told to take instead crosses at D.</summary>
    [Theory]
    [InlineData("WAIT 90 TAXI A D C 19R CROSS 28R", 0)]
    [InlineData("WAIT 90 TAXI A D C 19R, CROSS 28R", 0)]
    [InlineData("WAIT 90 RTAXI A D C CROSS 28R", 0)]
    [InlineData("TAXI A D C 19R CROSS 28R", 20)]
    public void ACrossingOnATaxiNotYetCarriedOut_CountsWhereItsOwnRouteCrosses(string command, int reactionSeconds)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState crosser = CrosserBefore28R(room, 12);
        List<GroundNode> bars = [.. RunwayHoldBars.SameSideBars(room.Layout, room.RunwayHere("28R"), crosser.Position)];
        GroundNode onItsRoute = CrossingBarOf28R(room, crosser);
        GroundNode onTheNewRoute = Assert.Single(bars, bar => RunwayHoldBars.BarTaxiwayName(bar) == "D");
        Assert.Contains(onItsRoute, bars);
        Assert.Equal("E", RunwayHoldBars.BarTaxiwayName(onItsRoute));

        SetRunDelay(room, reactionSeconds);
        room.Send(Other, command);
        Assert.NotEmpty(crosser.DeferredDispatches);
        Assert.Contains(Entries(room), entry => entry.Crosses && (entry.At == onTheNewRoute.Position));
    }

    [Fact]
    public void AClearanceQueuedForAPlaceOnItsWay_IsWaitedFor_UntilItIsDeleted()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrosserBefore28R(room, 90);
        room.Send(Other, "AT E CROSS 28R");
        room.Send(Other, "HOLD");
        ReadyIn(room, 1);
        AssertWaits(room, Across, "E", 60);

        AssertTakenBackBy(room, "DELCOND");
        AssertHeGetsOff(room);
        Assert.Equal(1, TimesAsked(room));
    }

    [Fact]
    public void AClearanceOnATimer_IsWaitedFor_UntilItIsAcross()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        ReadyIn(room, 1);
        room.Send(Other, "WAIT 30 CROSS 28R");

        AssertOrderedOnceItIsAcross(room);
        Assert.Equal(1, TimesAsked(room));
    }

    [Fact]
    public void ACrossingGivenInTheExit_IsWaitedFor_UntilItHoldsShort()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState lander = LeavesTheParallelAt(room, "L", 2500);
        room.Send(Other, "CROSS 28R");
        Assert.NotNull(lander.Phases!.PreClearedCrossing);
        ReadyIn(room, 1);
        AssertWaits(room, Across, "L", 20);
        Assert.NotNull(lander.Phases!.PreClearedCrossing);

        AssertTakenBackBy(room, "HS 28R");
        AssertHeGetsOff(room);
        Assert.False(IsAcross(room), State(room));
        Assert.Equal(1, TimesAsked(room));
    }

    [Fact]
    public void ACrossingGivenInTheExit_IsWaitedFor_UntilItIsAcross()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        LeavesTheParallelAt(room, "L", 2500);
        room.Send(Other, "CROSS 28R");
        ReadyIn(room, 1);

        AssertOrderedOnceItIsAcross(room);
        Assert.Equal(1, TimesAsked(room));
    }

    /// <summary>Which exit it takes is not known yet, so it may cross at any bar ahead of it.</summary>
    [Fact]
    public void ACrossingGivenOnTheRollout_IsWaitedFor_UntilItIsAcross()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState lander = RollsOutOn28L(room);
        ReadyIn(room, 1);
        room.Send(Other, "CROSS 28R");
        Assert.False(TickUntil(room, () => IsOrdered(room), 5), $"ordered: {State(room)}");
        Assert.IsType<LandingPhase>(lander.Phases!.CurrentPhase);
        Assert.True(room.TimesSaid(Other, "[Sim tower] Cancel SWA300's crossing of runway 28R, ") == 1, State(room));

        AssertOrderedOnceItIsAcross(room);
        Assert.Equal(1, TimesAsked(room));
    }

    /// <summary>He turns off at D too, a little before its bar.</summary>
    [Fact]
    public void ACrossingAtTheExitHeTakes_IsWaitedFor_UntilItIsAcross()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        LeavesTheParallelAt(room, "D", 7000);
        room.Send(Other, "CROSS 28R");
        ReadyIn(room, 1);
        AssertWaits(room, Across, "D", 10);

        AssertOrderedOnceItIsAcross(room);
        Assert.Equal(1, TimesAsked(room));
    }

    [Fact]
    public void ACrossingAtTheExitAfterHis_IsNotWaitedFor()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        LeavesTheParallelAt(room, "K", 7800);
        room.Send(Other, "CROSS 28R");
        Assert.NotEmpty(Entries(room));
        ReadyIn(room, 1);

        AssertOrderedWithinTwoSeconds(room);
        Assert.Equal(0, room.TimesSaid(Other, "Cancel"));
    }

    [Fact]
    public void ACrossingOnATaxiStoredBehindTheExit_IsWaitedFor_UntilItHoldsShort()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState lander = LeavesTheParallelWithATaxiStored(room);
        room.Send(Other, "CROSS 28R");
        Assert.NotNull(lander.Phases!.TaxiRoute);
        ReadyIn(room, 1);
        AssertWaits(room, Across, "L", 20);
        Assert.NotNull(lander.Phases!.TaxiRoute);

        AssertTakenBackBy(room, "HS 28R");
        AssertHeGetsOff(room);
        Assert.False(IsAcross(room), State(room));
        Assert.Equal(1, TimesAsked(room));
    }

    [Fact]
    public void AFollowerClearedAcrossBoth_IsWaitedFor_BeforeItIsAcrossTheParallel()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState follower = FollowerHoldingAt(room, "28L");
        ReadyIn(room, 1);
        room.Send(Other, "CROSS 28L 28R");
        room.TickUntil(() => false, 2);
        Assert.IsType<CrossingRunwayPhase>(follower.Phases?.CurrentPhase);
        Assert.Equal(1, TimesAsked(room, Across, "E"));

        AssertOrderedOnceItIsAcross(room);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void OneClearedAcrossFromItsLahsoHold_IsWaitedFor_UntilItIsAcross(int reactionSeconds)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState lander = HoldsShortOf28ROn19L(room);
        ReadyIn(room, 1);
        SetRunDelay(room, reactionSeconds);
        room.Send(Other, "CROSS 28R");
        ClearedRunwayEntry entry = Assert.Single(Entries(room));
        Assert.True(entry.Crosses);
        Assert.Equal(reactionSeconds == 0, entry.CanBeCancelled);
        Assert.InRange(GateTraffic.AlongFt(entry.At, room.RunwayHere("28R")), 4800, 5000);

        RunwayInfo runway = room.RunwayHere("28R");
        bool wasOnIt = false;
        Assert.True(
            TickUntil(
                room,
                () =>
                {
                    wasOnIt |= RunwayOccupancy.IsOnPavement(lander, runway);
                    return IsOrdered(room);
                },
                200
            ),
            State(room)
        );
        Assert.True(wasOnIt && !RunwayOccupancy.IsOnPavement(lander, runway), $"ordered ahead of it: {State(room)}");
        AssertHeGetsOff(room);
    }

    [Fact]
    public void ACrossingTheRoomClearsItself_IsWaitedFor()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        room.Engine.Scenario!.AutoCrossRunwayMode = AutoCrossRunwayMode.All;
        CrosserBefore28R(room, 9);
        room.Send(Other, "HOLD");
        ReadyIn(room, 1);
        AssertWaits(room, Across, "E", 30);

        AssertTakenBackBy(room, "HS 28R");
        AssertHeGetsOff(room);
        Assert.Equal(1, TimesAsked(room));
    }

    /// <summary>He stands past E and L, or leaves the runway before them.</summary>
    [Theory]
    [InlineData("taxi from the bar", 7500)]
    [InlineData("taxi from the bar", 1000)]
    [InlineData("on a condition", 7500)]
    [InlineData("on a condition", 1000)]
    [InlineData("line-up at the bar", 7500)]
    [InlineData("line-up at the bar", 1000)]
    [InlineData("in the exit", 7500)]
    [InlineData("in the exit", 1000)]
    [InlineData("behind the exit", 7500)]
    [InlineData("behind the exit", 1000)]
    [InlineData("following over the parallel", 7500)]
    [InlineData("following over the parallel", 1000)]
    public void AClearanceBehindHimOrBeyondHisExit_IsNotWaitedFor(string home, double pilotAtFt)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        switch (home)
        {
            case "taxi from the bar":
                TaxiesFromItsBarAndIsHeld(room);
                break;
            case "on a condition":
                HoldingAtItsBar(room);
                room.Send(Other, "WAIT 90 CROSS 28R");
                break;
            case "line-up at the bar":
                HoldingAtItsBar(room);
                SetRunDelay(room, 20);
                room.Send(Other, "LUAW 28R");
                break;
            case "in the exit":
                LeavesTheParallelAt(room, "L", 2500);
                room.Send(Other, "CROSS 28R");
                break;
            case "behind the exit":
                LeavesTheParallelWithATaxiStored(room);
                room.Send(Other, "CROSS 28R");
                break;
            default:
                FollowerHoldingAt(room, "28L");
                room.Send(Other, "CROSS 28L 28R");
                break;
        }

        Assert.NotEmpty(Entries(room));
        ReadyAt(room, "28R", pilotAtFt);
        AssertOrderedWithinTwoSeconds(room);
        Assert.Equal(0, room.TimesSaid(Other, "Cancel"));
    }

    [Theory]
    [InlineData("WAIT 90 CROSS 28L")]
    [InlineData("WAIT 90 CROSS 19L")]
    [InlineData("WAIT 90 LUAW 28L")]
    public void AClearanceForAnotherRunway_IsNotWaitedFor(string command)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        ReadyIn(room, 1);
        room.Send(Other, command);

        AssertOrderedWithinTwoSeconds(room);
        Assert.Equal(0, room.TimesSaid(Other, "Cancel"));
    }

    /// <summary>It waits for him to have gone, so to wait for it would keep both where they are for good.</summary>
    [Fact]
    public void AClearanceThatWaitsForHim_IsNotWaitedFor()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        ReadyIn(room, 1);
        room.Send(Other, $"BEHIND {Pilot} TAXI E 19R CROSS 28R");
        AircraftState crosser = room.Aircraft(Other);
        Assert.Single(crosser.DeferredDispatches);
        Assert.Empty(Entries(room));
        Assert.NotEmpty(ClearedRunwayEntry.Of(crosser, room.RunwayHere("28R"), room.Layout, Third, isSoloRoom: true));

        AssertOrderedWithinTwoSeconds(room);
        Assert.Equal(0, room.TimesSaid(Other, "Cancel"));
    }

    [Fact]
    public void ALanderLeavingTheParallelWithNoCrossing_IsNotWaitedFor()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        LeavesTheParallelAt(room, "L", 2500);
        ReadyIn(room, 1);

        AssertOrderedWithinTwoSeconds(room);
        Assert.Equal(0, room.TimesSaid(Other, "Cancel"));
    }

    [Theory]
    [InlineData("taxi from the bar")]
    [InlineData("in the exit")]
    public void RestoredInTheMiddleOfTheWait_HeIsOrderedOffInTheSameSecond(string home)
    {
        if ((OrderedAfter(home, restoredAfter: null) is not { } control) || (OrderedAfter(home, restoredAfter: 10) is not { } restored))
        {
            return;
        }

        Assert.InRange(control, 21, 250);
        Assert.Equal(control, restored);
    }

    /// <summary>
    /// Seconds from ready to the order, the other aircraft going across 28R from the 20th on or as its exit takes it, the room restored after
    /// <paramref name="restoredAfter"/> of them.
    /// </summary>
    private static int? OrderedAfter(string home, int? restoredAfter)
    {
        if (Load("SFO", null) is not { } room)
        {
            return null;
        }

        if (home == "taxi from the bar")
        {
            TaxiesFromItsBarAndIsHeld(room);
        }
        else
        {
            LeavesTheParallelAt(room, "L", 2500);
            room.Send(Other, "CROSS 28R");
        }

        ReadyIn(room, 1);
        for (int second = 0; second < 250; second++)
        {
            if (second == restoredAfter)
            {
                Assert.NotEmpty(Entries(room));
                Restore(room);
                Assert.NotEmpty(Entries(room));
            }

            if ((second == 20) && (home == "taxi from the bar"))
            {
                room.Send(Other, "RES");
            }

            room.Engine.TickOneSecond();
            if (IsOrdered(room))
            {
                Assert.True(IsAcross(room), State(room));
                return second;
            }
        }

        throw new InvalidOperationException($"no order: {State(room)}");
    }

    /// <summary>Cleared across 28R and told to taxi on at its bar, and to hold position before it has moved.</summary>
    private static void TaxiesFromItsBarAndIsHeld(SfoDepartureRoom room)
    {
        HoldingAtItsBar(room);
        room.Send(Other, "CROSS 28R, TAXIAUTO 19R");
        room.Send(Other, "HOLD");
    }

    /// <summary>The other aircraft, just landed on 28L and at rest <paramref name="alongFt"/> down it, leaves it to the right at a taxiway.</summary>
    internal static AircraftState LeavesTheParallelAt(SfoDepartureRoom room, string taxiway, double alongFt)
    {
        AircraftState lander = room.LineUpAt(Other, "28L", alongFt);
        lander.Phases = new PhaseList
        {
            AssignedRunway = room.RunwayHere("28L"),
            RequestedExit = new ExitPreference { Taxiway = taxiway, Side = ExitSide.Right },
        };
        lander.Phases.Add(new RunwayExitPhase());
        lander.Phases.Start(CommandDispatcher.BuildMinimalContext(lander, ActiveRunways.Empty, room.Layout));
        return lander;
    }

    /// <summary>The other aircraft slows down after its landing on 28L, no exit chosen, with taxiways to 28R ahead of it.</summary>
    internal static AircraftState RollsOutOn28L(SfoDepartureRoom room)
    {
        AircraftState lander = room.LineUpAt(Other, "28L", 1500);
        lander.IndicatedAirspeed = 110;
        lander.Phases = new PhaseList { AssignedRunway = room.RunwayHere("28L") };
        lander.Phases.Add(new LandingPhase());
        lander.Phases.Add(new RunwayExitPhase());
        lander.Phases.Start(CommandDispatcher.BuildMinimalContext(lander, ActiveRunways.Empty, room.Layout));
        return lander;
    }

    /// <summary>As <see cref="LeavesTheParallelAt"/> at L, with a taxi to 19R stored for after the exit.</summary>
    private static AircraftState LeavesTheParallelWithATaxiStored(SfoDepartureRoom room)
    {
        HoldsAfterItsExitAtL(room);
        room.Send(Other, "TAXIAUTO 19R");
        TaxiRoute route = room.Aircraft(Other).Ground.AssignedTaxiRoute!;
        AircraftState lander = LeavesTheParallelAt(room, "L", 2500);
        lander.Ground.AssignedTaxiRoute = null;
        lander.Phases!.TaxiRoute = route;
        lander.Phases.StoredTaxiDestinationRunway = "19R";
        return lander;
    }

    /// <summary>The other aircraft stands on L between the parallels after its exit from 28L, facing 28R.</summary>
    internal static void HoldsAfterItsExitAtL(SfoDepartureRoom room)
    {
        AircraftState lander = LeavesTheParallelAt(room, "L", 3500);
        Assert.True(room.TickUntil(() => lander.Phases?.CurrentPhase is HoldingAfterExitPhase or HoldingShortPhase, 200), State(room));
        if (lander.Phases!.CurrentPhase is HoldingShortPhase hold)
        {
            StartPhase(room, lander, "28L", new HoldingAfterExitPhase("28L", "L", hold.HoldShort.NodeId, null));
        }

        lander.Ground.AssignedTaxiRoute = null;
        lander.Ground.CurrentTaxiway = "L";
    }

    /// <summary>The third aircraft stands on E beyond 28R, for a follower to follow.</summary>
    private static void LeadStandsAcross(SfoDepartureRoom room)
    {
        room.Send(Third, "TAXIAUTO 19R");
        AircraftState lead = room.Aircraft(Third);
        TaxiRoute route = lead.Ground.AssignedTaxiRoute!;
        route.HoldShortPoints.FindAll(bar => bar.Reason == HoldShortReason.RunwayCrossing).ForEach(bar => bar.IsCleared = true);
        SfoDepartureRoom.PutBefore(lead, route.Segments[^2].Edge.ToNode, 1);
        room.Send(Third, "HOLD");
    }

    /// <summary>The other aircraft follows the third and has stopped short of <paramref name="designator"/>, with no clearance.</summary>
    internal static AircraftState FollowerHoldingAt(SfoDepartureRoom room, string designator)
    {
        AircraftState follower = CrosserBefore28R(room, designator == "28R" ? 12 : 30);
        LeadStandsAcross(room);
        room.Send(Other, $"FOLLOWG {Third}");
        Assert.True(room.TickUntil(() => follower.Phases?.CurrentPhase is HoldingShortPhase, 60), $"never held: {State(room)}");
        Assert.Contains(designator, ((HoldingShortPhase)follower.Phases!.CurrentPhase!).HoldShort.TargetName, StringComparison.Ordinal);
        return follower;
    }

    /// <summary>The other aircraft, landed on 19L with a hold short of 28R in force, stands before 28R.</summary>
    internal static AircraftState HoldsShortOf28ROn19L(SfoDepartureRoom room)
    {
        double toItFt = SfoDepartureRoom.IntersectionFt("19L", "28R");
        AircraftState lander = room.LineUpAt(Other, "19L", toItFt - 500);
        lander.Phases = new PhaseList { AssignedRunway = room.RunwayHere("19L") };
        lander.Phases.Add(new RunwayHoldingPhase("10L/28R"));
        lander.Phases.Add(new RunwayExitPhase());
        lander.Phases.Start(CommandDispatcher.BuildMinimalContext(lander, ActiveRunways.Empty, room.Layout));
        return lander;
    }

    internal static IReadOnlyList<ClearedRunwayEntry> Entries(SfoDepartureRoom room) =>
        ClearedRunwayEntry.Of(room.Aircraft(Other), room.RunwayHere("28R"), room.Layout, Pilot, room.Engine.Scenario!.SoloTrainingMode);

    internal static int TimesAsked(SfoDepartureRoom room) => room.TimesSaid(Other, "[Sim tower] Cancel");

    private static int TimesAsked(SfoDepartureRoom room, string kind, string taxiway) =>
        room.Heard(Other)
            .Split(" | ")
            .Count(line =>
                line.Contains("[Sim tower] Cancel", StringComparison.Ordinal)
                && line.Contains(Other, StringComparison.Ordinal)
                && line.Contains($"{kind} runway 28R at {taxiway},", StringComparison.Ordinal)
            );

    internal static string State(SfoDepartureRoom room)
    {
        AircraftState other = room.Aircraft(Other);
        return $"the pilot in {room.Aircraft(Pilot).Phases?.CurrentPhase?.Name}, the other in {other.Phases?.CurrentPhase?.Name} at "
            + $"{other.GroundSpeed:0} kt, {GateTraffic.AlongFt(other.Position, room.RunwayHere("28R")):0} ft down 28R, exit "
            + $"{(other.Phases?.CurrentPhase as RunwayExitPhase)?.HoldTaxiway}; {room.Heard(Pilot)} || {room.Heard(Other)}";
    }

    internal static void AssertWaits(SfoDepartureRoom room, string kind, string taxiway, int seconds)
    {
        Assert.False(TickUntil(room, () => IsOrdered(room), seconds), $"ordered: {State(room)}");
        Assert.True(TimesAsked(room, kind, taxiway) == 1, State(room));
        Assert.Equal(1, TimesAsked(room));
    }

    private static void AssertWaitsInSilence(SfoDepartureRoom room, int seconds)
    {
        Assert.False(TickUntil(room, () => IsOrdered(room), seconds), $"ordered: {State(room)}");
        Assert.True(TimesAsked(room) == 0, State(room));
    }

    internal static void AssertTakenBackBy(SfoDepartureRoom room, string command)
    {
        Assert.NotEmpty(Entries(room));
        room.Send(Other, command);
        Assert.Empty(Entries(room));
        AssertOrderedWithinTwoSeconds(room);
    }

    internal static void AssertOrderedOnceItIsAcross(SfoDepartureRoom room)
    {
        Assert.True(TickUntil(room, () => IsOrdered(room), 250), $"no order: {State(room)}");
        Assert.True(IsAcross(room), $"ordered ahead of it: {State(room)}");
        AssertHeGetsOff(room);
    }
}
