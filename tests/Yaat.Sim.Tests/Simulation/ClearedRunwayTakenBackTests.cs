using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Simulation.ClearedRunwayEntryHomesTests;
using static Yaat.Sim.Tests.Simulation.SimulatedTowerCancelsCrossingTests;
using static Yaat.Sim.Tests.Simulation.SimulatedTowerTaxiBackTests;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// A clearance across 28R that has not taken effect yet counts for the pilot who gave up his takeoff there, and HS 28R takes it back, with the
/// rest of the taxi left as it was.
/// </summary>
[Collection("NavDbMutator")]
public class ClearedRunwayTakenBackTests
{
    private const string Pilot = "SWA200";
    private const string Other = "SWA300";
    private const string Third = "SWA400";
    private const string Across = "crossing of";
    private const string CouldNotApply = "could not apply";

    public ClearedRunwayTakenBackTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData("WAIT 90 TAXIAUTO 19R")]
    [InlineData("WAIT 90 TAXI E 19R")]
    [InlineData("WAIT 90 RES")]
    [InlineData("BEHIND SWA400 TAXI E 19R")]
    [InlineData("ONHO TAXIAUTO 19R")]
    public void ATaxiOnAConditionAtTheBar_IsWaitedFor_ThoughItNamesNoCrossing(string command)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        room.HoldShortAt(Third, "1R", room.Bar("1R", 0));
        ReadyIn(room, 1);
        room.Send(Other, command);

        AssertWaits(room, Across, "E", 30);
        AssertTakenBackBy(room, "HS 28R");
        AssertHoldsShortAndGoesAfterHim(room);
        Assert.Equal(1, TimesAsked(room));
    }

    [Theory]
    [InlineData("WAIT 90 RTAXI E", 0)]
    [InlineData("WAIT 90 FOLLOWG SWA400", 0)]
    [InlineData("WAIT 90 TAXI E 19R HS 28R", 0)]
    [InlineData("WAIT 90 TAXIAUTO 19R, HS 28R", 0)]
    [InlineData("WAIT 90 RES HS 28R", 0)]
    [InlineData("TAXI E 19R HS 28R", 20)]
    [InlineData("TAXIAUTO 19R, HS 28R", 20)]
    [InlineData("RES HS 28R", 20)]
    public void WhatLeavesItsBarClosed_IsNotWaitedFor(string command, int reactionSeconds)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        SetRunDelay(room, reactionSeconds);
        room.Send(Other, command);
        Assert.NotEmpty(room.Aircraft(Other).DeferredDispatches);
        Assert.Empty(Entries(room));

        ReadyIn(room, 1);
        AssertOrderedWithinTwoSeconds(room);
        Assert.Equal(0, room.TimesSaid(Other, "Cancel"));
    }

    [Fact]
    public void RestoredWithACrossingQueuedForAPlace_HeIsOrderedOffInTheSameSecond()
    {
        if ((OrderedAfterItsQueuedCrossing(null) is not { } control) || (OrderedAfterItsQueuedCrossing(2) is not { } restored))
        {
            return;
        }

        Assert.InRange(control, 5, 250);
        Assert.Equal(control, restored);
    }

    private static int? OrderedAfterItsQueuedCrossing(int? restoredAfter)
    {
        if (Load("SFO", null) is not { } room)
        {
            return null;
        }

        CrosserBefore28R(room, 90);
        room.Send(Other, "CROSS 28L");
        room.Send(Other, "AT E CROSS 28R");
        ReadyIn(room, 1);
        for (int second = 0; second < 250; second++)
        {
            if (second == restoredAfter)
            {
                Assert.Contains(room.Aircraft(Other).Queue.Blocks, block => !block.IsApplied);
                Restore(room);
            }

            room.Engine.TickOneSecond();
            if (IsOrdered(room))
            {
                return second;
            }
        }

        throw new InvalidOperationException($"no order: {State(room)}");
    }

    [Fact]
    public void AnExitOntoHisRunwayFromALahsoHold_IsWaitedFor_AndNotAskedAbout()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState lander = LandsOn28RAndHoldsShortOf1L(room);
        ReadyAt(room, "1L", SfoDepartureRoom.IntersectionFt("1L", "28R") - 1200);
        room.Send(Other, "EXIT 1L");
        Assert.NotNull(lander.Phases!.LahsoHoldShort);
        AssertWaitedForUntilItHasEntered(room, lander);
    }

    [Fact]
    public void AnExitOntoHisRunwayGivenOnTheRollout_IsWaitedFor_AndNotAskedAbout()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState lander = RollsOutOn28R(room, 3500);
        ReadyAt(room, "1L", SfoDepartureRoom.IntersectionFt("1L", "28R") - 1200);
        Assert.Empty(EntriesOnto1L(room));
        room.Send(Other, "EXIT 1L");
        AssertWaitedForUntilItHasEntered(room, lander);
    }

    private static void AssertWaitedForUntilItHasEntered(SfoDepartureRoom room, AircraftState lander)
    {
        RunwayInfo runway = room.RunwayHere("1L");
        ClearedRunwayEntry entry = Assert.Single(EntriesOnto1L(room));
        Assert.False(entry.Crosses);
        Assert.False(entry.CanBeCancelled);
        Assert.Equal(SfoDepartureRoom.IntersectionFt("1L", "28R"), GateTraffic.AlongFt(entry.At, runway), 50.0);

        // In the tick it enters its nose is over the edge, and from then on it counts as an aircraft on the runway.
        bool entered = room.TickUntil(
            () =>
            {
                Assert.False(IsOrdered(room), $"ordered ahead of it: {State(room)}");
                Assert.True((EntriesOnto1L(room).Count > 0) || HasEntered(room), State(room));
                return RunwayOccupancy.IsOnPavement(lander, runway);
            },
            120
        );
        Assert.True(entered, $"never on it: {State(room)}");
        Assert.Equal(0, room.TimesSaid(Other, "[Sim tower] Cancel"));
    }

    private static IReadOnlyList<ClearedRunwayEntry> EntriesOnto1L(SfoDepartureRoom room) =>
        ClearedRunwayEntry.Of(room.Aircraft(Other), room.RunwayHere("1L"), room.Layout, Pilot);

    private static bool HasEntered(SfoDepartureRoom room)
    {
        AircraftState other = room.Aircraft(Other);
        RunwayInfo runway = room.RunwayHere("1L");
        return (RunwayOccupancy.Classify(other, runway, room.Layout) is not null) || RunwayOccupancy.IsOnPavement(other, runway);
    }

    [Theory]
    [InlineData(0, "WAIT 6 CROSS 28R")]
    [InlineData(6, "CROSS 28R")]
    public void ACrossingNotYetInEffectOnTheRollout_CountsAtEveryBarAhead(int reactionSeconds, string command)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState lander = RollsOutOn28L(room);
        ReadyIn(room, 1);
        SetRunDelay(room, reactionSeconds);
        room.Send(Other, command);
        Assert.NotEmpty(lander.DeferredDispatches);
        List<LatLon> notYet = [.. Entries(room).Select(entry => entry.At)];
        Assert.False(TickUntil(room, () => IsOrdered(room), 4), $"ordered: {State(room)}");

        Assert.True(room.TickUntil(() => lander.Phases!.PreClearedCrossing is not null, 10), State(room));
        List<LatLon> inEffect = [.. Entries(room).Select(entry => entry.At)];
        Assert.True(inEffect.Count > 1, State(room));
        Assert.All(inEffect, at => Assert.Contains(at, notYet));
        AssertOrderedOnceItIsAcross(room);
    }

    /// <summary>On its stand, with no route, it may be sent across at any bar.</summary>
    [Fact]
    public void ACrossingOnAConditionWithNoRoute_CountsAtEveryBar_AndIsTakenBack()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        room.Aircraft(Other).Ground.Layout = room.Layout;
        room.Send(Other, "WAIT 90 TAXI E 19R CROSS 28R");
        ReadyIn(room, 1);
        Assert.True(Entries(room).Count > 1, State(room));
        Assert.False(TickUntil(room, () => IsOrdered(room), 5), $"ordered: {State(room)}");
        Assert.Equal(1, TimesAsked(room));

        AssertTakenBackBy(room, "HS 28R");
        Assert.Single(room.Aircraft(Other).DeferredDispatches);
    }

    [Fact]
    public void ABareCrossingGivenWhileItCrossesTheParallel_IsAskedAbout_AndTakenBack()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrossesTheParallel(room, "CROSS 28L");
        ReadyIn(room, 1);
        room.Send(Other, "WAIT 20 CROSS");
        AssertWaits(room, Across, "E", 3);
        AssertTakenBackBy(room, "HS 28R");
        Assert.Empty(room.Aircraft(Other).DeferredDispatches);
        AssertHoldsShortAndGoesAfterHim(room);
    }

    [Fact]
    public void ABareCrossingNotReactedToWhileItCrossesTheParallel_IsWaitedFor()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrossesTheParallel(room, "CROSS 28L");
        ReadyIn(room, 1);
        SetRunDelay(room, 8);
        room.Send(Other, "CROSS");
        AssertWaits(room, Across, "E", 5);
        AssertOrderedOnceItIsAcross(room);
    }

    [Fact]
    public void ACrossingAheadOfOneThatCrossesTheParallel_IsTakenBack()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrossesTheParallel(room, "CROSS 28L 28R");
        ReadyIn(room, 1);
        AssertWaits(room, Across, "E", 2);
        AssertTakenBackBy(room, "HS 28R");
        AssertHoldsShortAndGoesAfterHim(room);
    }

    [Fact]
    public void AFollowersCrossingAheadWhileItCrossesTheParallel_IsTakenBack()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState follower = FollowerHoldingAt(room, "28L");
        ReadyIn(room, 1);
        room.Send(Other, "CROSS 28L 28R");
        Assert.True(room.TickUntil(() => follower.Phases?.CurrentPhase is CrossingRunwayPhase, 5), State(room));
        AssertTakenBackBy(room, "HS 28R");
        AssertHoldsShortAndGoesAfterHim(room);
    }

    /// <summary>No exit is chosen yet, so nothing says at which bar it would hold short.</summary>
    [Theory]
    [InlineData("CROSS 28R")]
    [InlineData("WAIT 5 CROSS 28R")]
    public void ACrossingGivenOnTheRollout_IsTakenBack(string command)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        RollsOutOn28L(room);
        ReadyIn(room, 1);
        room.Send(Other, command);
        Assert.All(Entries(room), entry => Assert.True(entry.CanBeCancelled));
        AssertTakenBackBy(room, "HS 28R");
        AssertHeGetsOff(room);
        Assert.False(IsAcross(room), State(room));
    }

    private static void CrossesTheParallel(SfoDepartureRoom room, string clearance)
    {
        AircraftState crosser = CrosserBefore28R(room, 30);
        room.Send(Other, clearance);
        Assert.True(room.TickUntil(() => crosser.Phases?.CurrentPhase is CrossingRunwayPhase, 60), State(room));
    }

    /// <summary>Each command as it is and across a restore between the HS and the fire.</summary>
    public static TheoryData<string, bool> OnACondition =>
        EachWithARestore(
            "BEHIND SWA400 TAXI E 19R CROSS 28R",
            "BEHIND SWA400 TAXI E 19R",
            "BEHIND SWA400 TAXI E 19R, CROSS 28R",
            "WAIT 15 CROSS 28R",
            "WAIT 15 CROSS",
            "WAIT 15 CROSS 28R; SQ 1234",
            "WAIT 15 TAXI E 19R CROSS 28R",
            "WAIT 15 TAXI E 19R",
            "WAIT 15 TAXIAUTO 19R",
            "WAIT 15 RTAXI E CROSS 28R",
            "WAIT 15 RES CROSS 28R",
            "WAIT 15 RES",
            "WAIT 15 LUAW 28R",
            "WAIT 15 CTO 28R"
        );

    private static TheoryData<string, bool> EachWithARestore(params string[] commands)
    {
        var rows = new TheoryData<string, bool>();
        foreach (string command in commands)
        {
            rows.Add(command, false);
            rows.Add(command, true);
        }

        return rows;
    }

    /// <summary>What is left of it fires, and the aircraft holds short of 28R until it is cleared across again.</summary>
    [Theory]
    [MemberData(nameof(OnACondition))]
    public void AClearanceOnACondition_IsTakenBackByHoldShort_AndTheRestStands(string command, bool restored)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        room.HoldShortAt(Third, "1R", room.Bar("1R", 0));
        ReadyIn(room, 1);
        room.Send(Other, command);
        Assert.False(TickUntil(room, () => IsOrdered(room), 3), $"ordered: {State(room)}");
        Assert.Equal(1, TimesAsked(room));

        room.Send(Other, "HS 28R");
        Assert.Empty(Entries(room));
        if (restored)
        {
            Restore(room);
            Assert.Empty(Entries(room));
        }

        AssertOrderedWithinTwoSeconds(room);
        if (command.StartsWith("BEHIND", StringComparison.Ordinal))
        {
            room.Engine.World.RemoveAircraft(Third);
        }

        Assert.False(TickUntil(room, () => IsAcross(room) || (room.Aircraft(Other).Phases?.CurrentPhase is CrossingRunwayPhase), 40), State(room));
        AircraftState other = room.Aircraft(Other);
        Assert.Empty(other.DeferredDispatches);
        Assert.Equal(0, room.TimesSaid(Other, CouldNotApply));
        Assert.DoesNotContain(other.Phases!.Phases.Skip(other.Phases.CurrentIndex), phase => phase is LineUpPhase or TakeoffPhase);
        AssertHoldsShortAndGoesAfterHim(room);
        Assert.Equal(1, TimesAsked(room));
    }

    /// <summary>Each command as it is and across a restore between the HS and the fire.</summary>
    public static TheoryData<string, bool> QueuedForAPlace =>
        EachWithARestore(
            "AT E CROSS 28R",
            "AT E CROSS",
            "AT E SQ 1234, CROSS 28R",
            "AT E TAXI E 19R CROSS 28R",
            "AT E TAXIAUTO 19R, CROSS 28R",
            "AT E RTAXI E CROSS 28R",
            "AT E RES CROSS 28R",
            "AT E LUAW 28R"
        );

    [Theory]
    [MemberData(nameof(QueuedForAPlace))]
    public void AClearanceQueuedForAPlace_IsTakenBackByHoldShort_AndTheRestStands(string command, bool restored)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrosserBefore28R(room, 90);
        room.Send(Other, "CROSS 28L");
        room.Send(Other, command);
        Assert.NotEmpty(Entries(room));

        room.Send(Other, "HS 28R");
        Assert.Empty(Entries(room));
        if (restored)
        {
            Restore(room);
        }

        ReadyIn(room, 1);
        AssertOrderedWithinTwoSeconds(room);
        Assert.Equal(0, TimesAsked(room));
        AssertHoldsShortAndGoesAfterHim(room);
        AircraftState other = room.Aircraft(Other);
        Assert.DoesNotContain(other.Queue.Blocks, block => !block.IsApplied);
        Assert.Equal(0, room.TimesSaid(Other, CouldNotApply));
        Assert.Equal(command.Contains("SQ 1234", StringComparison.Ordinal), other.Transponder.Code == 1234);
    }

    /// <summary>It never moves, so the distance never runs out.</summary>
    [Fact]
    public void AClearanceAfterADistance_IsTakenBackByHoldShort()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        ReadyIn(room, 1);
        room.Send(Other, "WAITD 0.5 CROSS 28R");
        AssertWaits(room, Across, "E", 5);
        AssertTakenBackBy(room, "HS 28R");
        Assert.Empty(room.Aircraft(Other).DeferredDispatches);
    }

    [Theory]
    [InlineData("WAIT 90 CROSS 28L 28R", "CROSS 28L")]
    [InlineData("WAIT 90 CROSS 28L 28R HS B", "CROSS 28L HS B")]
    [InlineData("WAIT 90 CROSS 28R HS B", "HS B")]
    [InlineData("WAIT 90 TAXI E 19R CROSS 28L 28R", "TAXI E RWY 19R CROSS 28L, HS 28R")]
    [InlineData("WAIT 90 SQ 1234; AT E CROSS 28L 28R", "SQ 1234; CROSS 28L")]
    public void TheOtherPartsOfTheClearance_Stay_AcrossARestoreToo(string command, string left)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrosserBefore28R(room, 60);
        room.Send(Other, command);
        room.Send(Other, "HS 28R");
        Assert.Equal(left, Payload(room));

        Restore(room);
        Assert.Equal(left, Payload(room));
        Assert.Empty(Entries(room));
    }

    private static string Payload(SfoDepartureRoom room) =>
        string.Join(
            "; ",
            Assert
                .Single(room.Aircraft(Other).DeferredDispatches)
                .Payload.Blocks.Select(block => string.Join(", ", block.Commands.Select(CommandDescriber.DescribeCommand)))
        );

    [Fact]
    public void HoldShortAtAPlace_TakesBackTheClearancesThereAlone()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldingAtItsBar(room);
        room.Send(Other, "WAIT 90 CROSS 28R");
        room.Engine.SendCommand(Other, "HS 28R@L");
        Assert.NotEmpty(Entries(room));

        room.Send(Other, "HS 28R@E");
        Assert.Empty(Entries(room));
    }

    [Fact]
    public void AClearanceForTheDepartureAtItsOwnBar_StaysWithHoldShort()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        room.HoldShortAt(Other, "28R", room.Bar("28R", 3000));
        room.Send(Other, "WAIT 90 CTO");
        Assert.NotEmpty(Entries(room));
        room.Engine.SendCommand(Other, "HS 28R");
        Assert.NotEmpty(Entries(room));
    }

    /// <summary>Its route never meets the runway, so holding short of it takes nothing from the taxi.</summary>
    [Fact]
    public void ATaxiAwayFromTheRunway_StillGoes_AfterHoldShort()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState other = room.LineUpAt(Other, "28R", 7500);
        StartPhase(room, other, "28R", new HoldingInPositionPhase());
        GroundNode bar = room
            .Layout.Nodes.Values.Where(node => RunwayOccupancy.IsBarOf(room.Layout, node.Id, room.RunwayHere("28R")))
            .Where(node => node.Edges.Exists(edge => edge.MatchesTaxiway("D")))
            .MaxBy(node => GeoMath.SignedCrossTrackDistanceNm(node.Position, GateTraffic.PointAlong(room.RunwayHere("28R"), 0), other.TrueHeading))!;
        other.Position = GeoMath.ProjectPoint(bar.Position, new TrueHeading(other.TrueHeading.Degrees + 90), 100 / GeoMath.FeetPerNm);
        other.TrueHeading = new TrueHeading(other.TrueHeading.Degrees + 90);
        other.TrueTrack = other.TrueHeading;
        StartPhase(room, other, "28R", new HoldingAfterExitPhase("28R", "D", bar.Id, null));
        other.Ground.CurrentTaxiway = "D";

        room.Send(Other, "WAIT 10 TAXIAUTO 19L");
        Assert.NotEmpty(Entries(room));
        room.Send(Other, "HS 28R");
        Assert.Empty(Entries(room));
        Assert.True(room.TickUntil(() => other.Phases?.CurrentPhase is TaxiingPhase, 30), $"{room.Heard(Other)}");
        Assert.DoesNotContain(other.Ground.AssignedTaxiRoute!.HoldShortPoints, point => point.TargetName!.Contains("28R", StringComparison.Ordinal));
        Assert.Equal(0, room.TimesSaid(Other, CouldNotApply));
    }

    [Fact]
    public void ACrossingFromTheLahsoHold_IsTakenBackByHoldShort()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState lander = HoldsShortOf28ROn19L(room);
        ReadyIn(room, 1);
        room.Send(Other, "CROSS 28R");
        Assert.True(Assert.Single(Entries(room)).CanBeCancelled);
        AssertTakenBackBy(room, "HS 28R");
        AssertHeGetsOff(room);
        Assert.IsType<RunwayHoldingPhase>(lander.Phases!.CurrentPhase);

        room.Send(Other, "CROSS 28R");
        Assert.True(room.TickUntil(() => lander.Phases!.CurrentPhase is RunwayExitPhase, 5), State(room));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    public void ACrossingAtADepartureBar_IsTakenBackByHoldShort_AndALineUpClearanceWorksAfterIt(int reactionSeconds)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState departure = HoldsForDepartureAtE(room);
        ReadyIn(room, 1);
        SetRunDelay(room, reactionSeconds);
        room.Send(Other, "CROSS 28R");
        Assert.NotEmpty(Entries(room));
        Assert.All(Entries(room), entry => Assert.True(entry.Crosses));

        HoldsShortBeforeItReactsToTheCrossing(room);
        Assert.Empty(Entries(room));
        Assert.IsType<HoldingShortPhase>(departure.Phases!.CurrentPhase);
        Assert.Equal(departure.Phases.Phases.Count - 1, departure.Phases.CurrentIndex);
        AssertOrderedWithinTwoSeconds(room);
        AssertHeGetsOff(room);

        SetRunDelay(room, 0);
        room.Send(Other, "LUAW");
        Assert.True(room.TickUntil(() => departure.Phases!.CurrentPhase is LinedUpAndWaitingPhase, 120), State(room));
        Assert.Equal("28R", departure.Phases!.AssignedRunway?.Designator);
    }

    [Fact]
    public void ALineUpClearanceAtADepartureBar_IsNotTakenBackByHoldShort()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        HoldsForDepartureAtE(room);
        room.Send(Other, "LUAW");
        room.Engine.SendCommand(Other, "HS 28R");
        Assert.False(Assert.Single(Entries(room)).Crosses);
    }

    private static AircraftState HoldsForDepartureAtE(SfoDepartureRoom room)
    {
        CrosserBefore28R(room, 5);
        AircraftState departure = room.HoldShortAt(Other, "28R", CrossingBarOf28R(room, room.Aircraft(Other)));
        departure.Ground.AssignedTaxiRoute = null;
        return departure;
    }

    /// <summary>On the runway itself it is waited for as an aircraft on it, not for the bar it leaves by.</summary>
    [Fact]
    public void OneTaxiingOffHisRunway_IsWaitedForUntilItIsOff_AndNotAskedAbout()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState leaver = room.LineUpAt(Other, "28R", 6100);
        StartPhase(room, leaver, "28R", new HoldingInPositionPhase());
        room.Send(Other, "TAXI E 19R");
        List<HoldShortPoint> cleared = leaver.Ground.AssignedTaxiRoute!.HoldShortPoints.FindAll(bar => bar.IsCleared);
        Assert.Contains(cleared, bar => bar.TargetName!.Contains("28R", StringComparison.Ordinal));
        Assert.Empty(Entries(room));

        ReadyIn(room, 1);
        RunwayInfo runway = room.RunwayHere("28R");
        Assert.True(TickUntil(room, () => IsOrdered(room), 250), State(room));
        Assert.False(RunwayOccupancy.IsOnPavement(leaver, runway), $"ordered with it on the runway: {State(room)}");
        Assert.Equal(0, room.TimesSaid(Other, "Cancel"));
    }

    /// <summary>The other aircraft, cleared to land on 28R and hold short of 1L, has landed and holds there.</summary>
    private static AircraftState LandsOn28RAndHoldsShortOf1L(SfoDepartureRoom room)
    {
        AircraftState lander = OnFinalFor28R(room, "E75L", 135);
        room.Send(Other, "LAHSO 1L");
        Assert.True(lander.Phases!.LahsoHoldShort is not null, $"declined: {room.Heard(Other)}");
        Assert.True(room.TickUntil(() => (lander.Phases!.CurrentPhase is RunwayHoldingPhase) && (lander.GroundSpeed < 0.5), 300), State(room));
        return lander;
    }

    private static AircraftState OnFinalFor28R(SfoDepartureRoom room, string type, double speedKts)
    {
        AircraftState lander = room.Aircraft(Other);
        RunwayInfo landing = room.RunwayHere("28R");
        lander.AircraftType = type;
        lander.TrueHeading = landing.TrueHeading;
        lander.TrueTrack = landing.TrueHeading;
        LatLon threshold = LandingThreshold.Resolve(landing, room.Layout);
        lander.Position = GeoMath.ProjectPoint(threshold, landing.TrueHeading.ToReciprocal(), 1.0);
        lander.Altitude = GlideSlopeGeometry.AltitudeAtDistance(1.0, landing.ElevationFt, AircraftCategorization.Categorize(lander.AircraftType));
        lander.IndicatedAirspeed = speedKts;
        lander.IsOnGround = false;
        lander.Ground.Layout = room.Layout;
        lander.Phases = new PhaseList { AssignedRunway = landing };
        lander.Phases.Add(new FinalApproachPhase { SkipInterceptCheck = true });
        lander.Phases.Add(new LandingPhase());
        lander.Phases.Start(CommandDispatcher.BuildMinimalContext(lander, ActiveRunways.Empty, room.Layout));
        return lander;
    }

    /// <summary>The other aircraft slows down after its landing on 28R, <paramref name="beforeFt"/> before 1L.</summary>
    private static AircraftState RollsOutOn28R(SfoDepartureRoom room, double beforeFt)
    {
        AircraftState lander = room.LineUpAt(Other, "28R", SfoDepartureRoom.IntersectionFt("28R", "1L") - beforeFt);
        lander.IndicatedAirspeed = 70;
        lander.Phases = new PhaseList { AssignedRunway = room.RunwayHere("28R") };
        lander.Phases.Add(new LandingPhase());
        lander.Phases.Add(new RunwayExitPhase());
        lander.Phases.Start(CommandDispatcher.BuildMinimalContext(lander, ActiveRunways.Empty, room.Layout));
        return lander;
    }
}
