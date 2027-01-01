using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.Simulation.ClearedRunwayEntryHomesTests;
using static Yaat.Sim.Tests.Simulation.ClearedRunwayTakenBackTests;
using static Yaat.Sim.Tests.Simulation.SimulatedTowerCancelsCrossingTests;
using static Yaat.Sim.Tests.Simulation.SimulatedTowerTaxiBackTests;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>What becomes of a taxi for later after a hold short of 28R, for each way to give the crossing, the hold short and the taxi.</summary>
public class ClearedRunwayTakenBackTableTests
{
    private const string Other = "SWA300";
    private const string Third = "SWA400";
    private const string NotApplied = "not applied: not on the route";
    private const string Short = "short of the bar";
    private const string At = "at the bar";
    private const string Past = "past the bar";
    private const string NoRoute = "with no route";

    /// <summary>The CROSS in a transmission of its own: given after the taxi and due after it, or before both.</summary>
    private const string Behind = "|WAIT 7 CROSS 28R";
    private const string Ahead = "<WAIT 3 CROSS 28R";

    /// <summary>
    /// The place, the taxi with its crossing, the hold shorts one after the other, auto-cross, and what becomes of it. Short of the bar, at it or
    /// with no route it holds short whatever the form, so each form has one row there, with auto-cross on where a lost crossing could come back
    /// by it. Past the bar the TAXI and the TAXIAUTO come back across the runway, and the RTAXI and the RES never do. There the hold short is
    /// refused when nothing given for later names a crossing, so that auto-cross still crosses; a route that never comes back goes on, with a
    /// warning when it was given the hold short. A hold short at one place leaves a CROSS with its taxi, and where the route has no such
    /// crossing the block is refused whole. Behind a RES a bare CROSS is for the next bar of the route, which is none of 28R there.
    /// </summary>
    [Theory]
    [InlineData(Short, "TAXI E 19R CROSS 28R", "HS 28R", true, "holds")]
    [InlineData(Short, "TAXI E 19R, CROSS 28R", "HS 28R", true, "holds")]
    [InlineData(Short, "TAXI E 19R; CROSS 28R", "HS 28R", true, "holds")]
    [InlineData(Short, "TAXI E 19R, CROSS", "HS 28R", true, "holds")]
    [InlineData(Short, "TAXI E 19R", "HS 28R", true, "holds")]
    [InlineData(Short, "TAXI E 19R" + Behind, "HS 28R", true, "holds")]
    [InlineData(Short, "TAXI E 19R" + Ahead, "HS 28R", true, "holds")]
    [InlineData(Short, "TAXI E 19R CROSS 28R", "HS 28R@E", false, "holds")]
    [InlineData(Short, "TAXI E 19R, CROSS 28R", "HS 28R@E", false, "holds")]
    [InlineData(Short, "TAXI E 19R; CROSS 28R", "HS 28R@E", false, "holds")]
    [InlineData(Short, "TAXI E 19R, CROSS", "HS 28R@E", false, "holds")]
    [InlineData(Short, "TAXI E 19R", "HS 28R@E", true, "holds")]
    [InlineData(Short, "TAXI E 19R" + Behind, "HS 28R@E", false, "holds")]
    [InlineData(Short, "TAXI E 19R" + Ahead, "HS 28R@E", false, "holds")]
    [InlineData(At, "TAXIAUTO 19R", "HS 28R", true, "holds")]
    [InlineData(At, "RTAXI E CROSS 28R", "HS 28R", false, "holds")]
    [InlineData(At, "RES CROSS 28R", "HS 28R", false, "holds")]
    [InlineData(At, "TAXIAUTO 19R; CROSS 28R", "HS 28R@E", false, "holds")]
    [InlineData(At, "RTAXI E, CROSS", "HS 28R@E", false, "holds")]
    [InlineData(At, "RES, CROSS", "HS 28R@E", false, "holds")]
    [InlineData(Short, "RES, CROSS", "HS 28R", true, "holds")]
    [InlineData(Short, "RES" + Behind, "HS 28R@E", false, "holds")]
    [InlineData(NoRoute, "TAXI E 19R CROSS 28R", "HS 28R", false, "holds")]
    [InlineData(NoRoute, "TAXIAUTO 19R" + Behind, "HS 28R@E", false, "holds")]
    [InlineData(At, "TAXI E 19R, CROSS 28R", "HS 28R|HS 28R", false, "holds")]
    [InlineData(At, "TAXI E 19R, CROSS 28R", "HS 28R@E|HS 28R@E", false, "holds")]
    [InlineData(At, "TAXI E 19R, CROSS 28R", "HS 28R@E|HS 28R", false, "holds")]
    [InlineData(Past, "TAXI E B 1L", "HS 28R", true, "crosses")]
    [InlineData(Past, "TAXI E B 1L", "HS 28R", false, "holds")]
    [InlineData(Past, "TAXI E B 1L, CROSS 28R", "HS 28R", true, "holds")]
    [InlineData(Past, "TAXI E B 1L, CROSS 28R", "HS 28R@E", true, "holds")]
    [InlineData(Past, "TAXI E B 1L" + Behind, "HS 28R", true, "holds")]
    [InlineData(Past, "TAXI E B 1L" + Behind, "HS 28R@E", true, "holds")]
    [InlineData(Past, "TAXI E B 1L" + Ahead, "HS 28R", true, "holds")]
    [InlineData(Past, "TAXIAUTO 1L" + Behind, "HS 28R@E", true, "holds")]
    [InlineData(Past, "RTAXI E", "HS 28R", false, "goes on")]
    [InlineData(Past, "RTAXI E CROSS 28R", "HS 28R", false, "warned")]
    [InlineData(Past, "RTAXI E CROSS 28R", "HS 28R@E", false, "warned")]
    [InlineData(Past, "RTAXI E CROSS 28R", "HS 28R|HS 28R", false, "warned")]
    [InlineData(Past, "RTAXI E" + Behind, "HS 28R@E", false, "warned")]
    [InlineData(Past, "RTAXI E" + Ahead, "HS 28R", false, "warned")]
    [InlineData(Past, "RTAXI E, CROSS 28R", "HS 28R@E", false, "refused")]
    [InlineData(Past, "RES, CROSS", "HS 28R", false, "goes on")]
    [InlineData(Past, "RES, CROSS 28R", "HS 28R", false, "warned")]
    [InlineData(Past, "RES; CROSS 28R", "HS 28R@E", false, "warned")]
    [InlineData(Past, "RES CROSS 28R", "HS 28R", false, "warned")]
    [InlineData(Past, "RES CROSS 28R", "HS 28R@E", false, "warned")]
    [InlineData(Past, "TAXI E B 1L, CROSS 28R", "HS 28R|HS 28R", true, "holds")]
    [InlineData(Past, "TAXI E B 1L, CROSS 28R", "HS 28R@E|HS 28R", true, "holds")]
    [InlineData(Past, "RES" + Behind, "HS 28R", false, "warned")]
    [InlineData(Past, "RES, CROSS 28R", "HS 28R@E", false, "refused")]
    public void ATaxiForLater_AfterHoldShort(string place, string command, string holdShort, bool autoCross, string expected)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        PutAt(room, place);
        AssertOutcome(room, expected, command, holdShort, autoCross);
    }

    /// <summary>The same taxis with no hold short, so that the table above says something.</summary>
    [Theory]
    [InlineData(At, "TAXI E 19R CROSS 28R")]
    [InlineData(At, "TAXI E 19R, CROSS")]
    [InlineData(At, "TAXIAUTO 19R; CROSS 28R")]
    [InlineData(At, "RTAXI E, CROSS 28R")]
    [InlineData(At, "RES CROSS 28R")]
    [InlineData(Short, "TAXI E 19R, CROSS 28R")]
    [InlineData(Short, "TAXIAUTO 19R, CROSS")]
    [InlineData(Short, "RTAXI E, CROSS")]
    [InlineData(Past, "TAXI E B 1L CROSS 28R")]
    [InlineData(NoRoute, "TAXI E 19R CROSS 28R")]
    public void ATaxiForLater_WithNoHoldShort_Crosses(string place, string command)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        PutAt(room, place);
        AssertOutcome(room, "crosses", command, "", autoCross: false);
    }

    private static void AssertOutcome(SfoDepartureRoom room, string expected, string command, string holdShorts, bool autoCross)
    {
        room.Engine.Scenario!.AutoCrossRunwayMode = autoCross ? AutoCrossRunwayMode.All : AutoCrossRunwayMode.Off;
        GiveForLater(room, command);
        foreach (string holdShort in holdShorts.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            room.Engine.SendCommand(Other, holdShort);
        }

        room.Aircraft(Other).DeferredDispatches.ForEach(AssertReadsBackAsItsPayload);
        string payload = Payloads(room);
        List<string> warnings = WarningsIn(room);
        string outcome = OutcomeOf(room, warnings);
        Assert.True(
            expected == outcome,
            $"{outcome} instead of {expected}, with {payload} waiting: {string.Join(" | ", warnings)} || {room.Heard(Other)}"
        );
    }

    private static void GiveForLater(SfoDepartureRoom room, string command)
    {
        string[] parts = command.Split('|', '<');
        string taxi = $"WAIT 4 {parts[0]}";
        string[] given =
            parts.Length == 1 ? [taxi]
            : command.Contains('<') ? [parts[1], taxi]
            : [taxi, parts[1]];
        foreach (string transmission in given)
        {
            room.Send(Other, transmission);
        }
    }

    internal static string Payloads(SfoDepartureRoom room) =>
        string.Join(" | ", room.Aircraft(Other).DeferredDispatches.Select(pending => PayloadOf(pending)));

    /// <summary>The warnings the terminal shows from now on.</summary>
    internal static List<string> WarningsIn(SfoDepartureRoom room)
    {
        List<string> warnings = [];
        room.Engine.WarningEmitted += (_, warning) => warnings.Add(warning);
        return warnings;
    }

    /// <summary>
    /// Whether it crosses 28R once the taxi is carried out, holds short of it, goes elsewhere with a warning or without one, or stands where it
    /// was since the taxi was refused.
    /// </summary>
    private static string OutcomeOf(SfoDepartureRoom room, List<string> warnings)
    {
        AircraftState other = room.Aircraft(Other);
        Assert.True(room.TickUntil(() => other.DeferredDispatches.Count == 0, 10), State(room));
        if ((BarAhead(other) is { } bar) && (FeetTo(other, bar) > 300))
        {
            SfoDepartureRoom.PutBefore(other, bar, 5);
        }

        bool went = false;
        bool crossed = room.TickUntil(
            () =>
            {
                went |= other.GroundSpeed > 1;
                return Crosses(room);
            },
            60
        );
        if (crossed)
        {
            return "crosses";
        }

        if (other.Phases?.CurrentPhase is HoldingShortPhase hold && hold.HoldShort.TargetName!.Contains("28R", StringComparison.Ordinal))
        {
            return "holds";
        }

        // Refused in a block of its own, the CROSS leaves the taxi as it is.
        if (!went)
        {
            return room.TimesSaid(Other, CouldNotApply) > 0 ? "refused" : "stays";
        }

        return warnings.Exists(IsNotApplied) || (room.TimesSaid(Other, CouldNotApply) > 0) ? "warned" : "goes on";
    }

    internal static bool IsNotApplied(string warning) => warning.Contains(NotApplied, StringComparison.Ordinal);

    private static double FeetTo(AircraftState aircraft, GroundNode bar)
    {
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        return route.RemainingDistanceFt(aircraft.Position, route.SegmentIndexAhead(bar.Id) + 1);
    }

    internal static bool Crosses(SfoDepartureRoom room) =>
        (room.Aircraft(Other).Phases?.CurrentPhase is CrossingRunwayPhase)
        || RunwayOccupancy.IsOnPavement(room.Aircraft(Other), room.RunwayHere("28R"));

    internal static GroundNode? BarAhead(AircraftState aircraft)
    {
        if (aircraft.Ground.AssignedTaxiRoute is not { } route)
        {
            return null;
        }

        HoldShortPoint? ahead = route
            .HoldShortPoints.Where(bar => bar.TargetName!.Contains("28R", StringComparison.Ordinal))
            .Where(bar => route.BindingSegmentIndexAhead(bar) != int.MaxValue)
            .MinBy(route.BindingSegmentIndexAhead);
        return ahead is null ? null : aircraft.Ground.Layout!.Nodes[ahead.NodeId];
    }

    /// <summary>A RES needs something to go on from, so away from the bar the aircraft is told to hold position.</summary>
    private static void PutAt(SfoDepartureRoom room, string place)
    {
        AircraftState other = room.Aircraft(Other);
        other.Ground.Layout = room.Layout;
        if (place == Short)
        {
            CrosserBefore28R(room, 14);
        }
        else if (place != NoRoute)
        {
            HoldingAtItsBar(room);
        }

        if (place == Past)
        {
            room.Send(Other, "CROSS 28R");
            Assert.True(room.TickUntil(() => IsAcross(room) && (other.Phases?.CurrentPhase is TaxiingPhase), 90), State(room));
        }

        if (place is Short or Past)
        {
            room.Send(Other, "HOLD");
        }
    }

    [Theory]
    [InlineData("WAIT 4 TAXI E 19R CROSS 28R", "HS 28R", "holds")]
    [InlineData("WAIT 4 TAXI E 19R CROSS 28R", "HS 28R@E", "holds")]
    [InlineData("WAIT 4 TAXIAUTO 19R; CROSS 28R", "HS 28R@E", "holds")]
    [InlineData("WAIT 4 RTAXI E, CROSS", "HS 28R", "holds")]
    [InlineData("WAIT 4 RES CROSS 28R", "HS 28R@E", "holds")]
    public void ATaxiForLater_AfterHoldShort_IsTheSameAcrossARestore(string command, string holdShort, string expected)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        PutAt(room, Short);
        room.Send(Other, command);
        room.Send(Other, holdShort);
        AssertReadsBackAsItsPayload(room);
        string left = Payload(room);

        Restore(room);
        Assert.Equal(left, Payload(room));
        Assert.Equal(expected, OutcomeOf(room, WarningsIn(room)));
    }

    /// <summary>What the hold short leaves of each command; the aircraft is short of both parallels.</summary>
    [Theory]
    [InlineData("TAXI E 19R; CROSS 28R", "HS 28R", "TAXI E RWY 19R, HS 28R")]
    [InlineData("TAXI E 19R, CROSS", "HS 28R", "TAXI E RWY 19R, HS 28R")]
    [InlineData("RTAXI E; CROSS", "HS 28R", "RTAXI E, HS 28R")]
    [InlineData("TAXIAUTO @41-12, CROSS 28R", "HS 28R", "TAXIAUTO @41-12, HS 28R")]
    [InlineData("CROSS 28L", "HS 28R", "CROSS 28L")]
    [InlineData("TAXI E 19R CROSS 28L 28R", "HS 28R", "TAXI E RWY 19R CROSS 28L, HS 28R")]
    [InlineData("TAXI A D C 19R CROSS 28R", "HS 28R@E", "TAXI A D C RWY 19R CROSS 28R, HS 28R@E")]
    [InlineData("TAXI E 19R, CROSS 28R", "HS 28R@E", "TAXI E RWY 19R, CROSS 28R, HS 28R@E")]
    [InlineData("TAXIAUTO 19R; CROSS 28R", "HS 28R@E", "TAXIAUTO 19R, HS 28R@E; CROSS 28R, HS 28R@E")]
    [InlineData("TAXI E 19R CROSS 28R, HS 28R@D", "HS 28R@E", "TAXI E RWY 19R CROSS 28R, HS 28R@E, HS 28R@D")]
    [InlineData("TAXI E 19R CROSS 28R, HS 28R@D", "HS 28R", "TAXI E RWY 19R, HS 28R, HS 28R@D")]
    [InlineData("TAXI E 19R CROSS 28R, HS 28R", "HS 28R@E", "TAXI E RWY 19R CROSS 28R, HS 28R")]
    public void WhatAHoldShortLeavesOfATaxiForLater(string command, string holdShort, string left)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrosserBefore28R(room, 60);
        room.Send(Other, $"WAIT 90 {command}");
        room.Send(Other, holdShort);
        Assert.Equal(left, Payload(room));
        AssertReadsBackAsItsPayload(room);
    }

    /// <summary>
    /// The taxi goes, and the hold short that finds nothing to hold short of is told once, whether typed with the taxi or added to it.
    /// </summary>
    [Theory]
    [InlineData(NoRoute, "TAXI A D C 19R", "HS 28R@E", false)]
    [InlineData(NoRoute, "TAXI A D C 19R CROSS 28R", "HS 28R@E", false)]
    [InlineData(NoRoute, "TAXI A D C 19R CROSS 28R", "HS 28R@E", true)]
    [InlineData(NoRoute, "TAXI A D C 19R, HS 28R@E", "", false)]
    [InlineData(NoRoute, "TAXI A D C 19R, HS 28R@E", "", true)]
    [InlineData(Short, "RES, HS 28R@D", "", false)]
    [InlineData(Past, "RES, HS 28R", "", false)]
    [InlineData(Past, "RES, CROSS 28R", "HS 28R", false)]
    public void AHoldShortNotOnTheRouteOfATaxiForLater_IsWarnedOfOnce(string place, string taxi, string holdShort, bool restored)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        PutAt(room, place);
        room.Send(Other, $"WAIT 4 {taxi}");
        if (holdShort.Length > 0)
        {
            room.Send(Other, holdShort);
        }

        if (restored)
        {
            Restore(room);
        }

        List<string> warnings = WarningsIn(room);
        AircraftState other = room.Aircraft(Other);
        Assert.True(room.TickUntil(() => other.DeferredDispatches.Count == 0, 6), State(room));
        Assert.True(room.TickUntil(() => other.GroundSpeed > 1, 20), State(room));
        string named = holdShort.Length > 0 ? holdShort : taxi[taxi.IndexOf("HS", StringComparison.Ordinal)..];
        Assert.Contains($"{named} {NotApplied}", Assert.Single(warnings, IsNotApplied), StringComparison.Ordinal);
    }

    /// <summary>A hold short at one place leaves the crossings at the others, so the simulated tower counts those.</summary>
    [Fact]
    public void ACrossingForLater_WithAHoldShortAtOnePlace_CountsAtTheOthers()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrosserBefore28R(room, 60);
        room.Send(Other, "WAIT 90 TAXI A D C 19R CROSS 28R, HS 28R@E");
        List<string?> taxiways = [.. Entries(room).Select(entry => TaxiwayOf(room, entry))];
        Assert.Contains("D", taxiways);
        Assert.DoesNotContain("E", taxiways);
        room.Send(Other, "HS 28R");
        Assert.Empty(Entries(room));
    }

    /// <summary>The route it is on crosses at E; the one it is told to take first crosses at D.</summary>
    [Theory]
    [InlineData("WAIT 90 RTAXI A D C; CROSS 28R")]
    [InlineData("WAIT 90 RTAXI A D C; CROSS")]
    [InlineData("AT E RTAXI A D C; CROSS 28R")]
    public void ACrossingBehindATaxiOfItsTransmission_CountsWhereTheNewRouteCrosses(string command)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        CrosserBefore28R(room, 60);
        room.Send(Other, command);
        Assert.Contains("D", Entries(room).Select(entry => TaxiwayOf(room, entry)));
        room.Send(Other, "HS 28R");
        Assert.Empty(Entries(room));
    }

    /// <summary>
    /// The CROSS comes in a transmission of its own behind a taxi that still waits, whose route crosses elsewhere than the present one.
    /// </summary>
    [Theory]
    [InlineData(false, "TAXI A D C 19R", "D", false)]
    [InlineData(false, "TAXI A D C 19R", "D", true)]
    [InlineData(true, "TAXI C E B 1L", "E", false)]
    [InlineData(true, "TAXI C E B 1L", "E", true)]
    public void ACrossingGivenAfterTheTaxiForLater_StaysWithTheHoldShortAtAPlaceBehindIt(bool afterAnExit, string taxi, string taxiway, bool restored)
    {
        if (StagedFor(afterAnExit) is not { } room)
        {
            return;
        }

        room.Send(Other, $"WAIT 4 {taxi}");
        room.Send(Other, "WAIT 7 CROSS 28R");
        room.Send(Other, $"HS 28R@{taxiway}");
        Assert.EndsWith($", HS 28R@{taxiway} | CROSS 28R, HS 28R@{taxiway}", Payloads(room), StringComparison.Ordinal);
        if (restored)
        {
            Restore(room);
        }

        Assert.True(HoldsShortAt(room, taxiway, afterAnExit), State(room));
    }

    /// <summary>
    /// Whether it ever holds short of 28R at <paramref name="taxiway"/> once all it was told has been carried out. The route from the exit first
    /// goes across at D, and comes back at E.
    /// </summary>
    private static bool HoldsShortAt(SfoDepartureRoom room, string taxiway, bool afterAnExit)
    {
        AircraftState other = room.Aircraft(Other);
        Assert.True(room.TickUntil(() => other.DeferredDispatches.Count == 0, 10), State(room));
        if (!afterAnExit)
        {
            SfoDepartureRoom.PutBefore(other, BarAhead(other)!, 5);
        }

        return room.TickUntil(
            () =>
                (other.Phases?.CurrentPhase is HoldingShortPhase hold)
                && hold.HoldShort.TargetName!.Contains("28R", StringComparison.Ordinal)
                && (RunwayHoldBars.BarTaxiwayName(room.Layout.Nodes[hold.HoldShort.NodeId]) == taxiway),
            400
        );
    }

    /// <summary>The same with no hold short, so that the row above says something.</summary>
    [Theory]
    [InlineData(false, "TAXI A D C 19R", "D")]
    [InlineData(true, "TAXI C E B 1L", "E")]
    public void ACrossingGivenAfterTheTaxiForLater_Crosses(bool afterAnExit, string taxi, string taxiway)
    {
        if (StagedFor(afterAnExit) is not { } room)
        {
            return;
        }

        room.Send(Other, $"WAIT 4 {taxi}");
        room.Send(Other, "WAIT 7 CROSS 28R");
        Assert.False(HoldsShortAt(room, taxiway, afterAnExit), State(room));
        Assert.True(IsAcross(room) != afterAnExit, State(room));
    }

    /// <summary>Which earlier command makes a CROSS one that may be for any bar; the present route crosses 28R at E.</summary>
    [Theory]
    [InlineData("WAIT 80 TAXI A D C 19R", 0, true)]
    [InlineData("AT E TAXI A D C 19R", 0, true)]
    [InlineData("BEHIND SWA400 TAXI A D C 19R", 0, true)]
    [InlineData("TAXI A D C 19R", 30, true)]
    [InlineData("TAXI E 19R", 0, false)]
    [InlineData("WAIT 80 RES", 0, false)]
    [InlineData("WAIT 80 FOLLOWG SWA400", 0, false)]
    public void ACrossingForLater_MayBeForAnyBar_WhileATaxiGivenBeforeItWaits(string earlier, int reactionSeconds, bool anyBar)
    {
        if (StagedFor(afterAnExit: false) is not { } room)
        {
            return;
        }

        room.HoldShortAt(Third, "1R", room.Bar("1R", 0));
        SetRunDelay(room, reactionSeconds);
        room.Send(Other, earlier);
        SetRunDelay(room, 0);
        room.Send(Other, "WAIT 90 CROSS 28R");
        Assert.Equal(anyBar, TaxiwaysOf(room).Contains("D"));
    }

    /// <summary>When each is due says nothing either, so the CROSS counts at every bar on the aircraft's side.</summary>
    [Fact]
    public void ACrossingForLater_GivenBeforeTheTaxi_MayBeForAnyBar()
    {
        if (StagedFor(afterAnExit: false) is not { } room)
        {
            return;
        }

        room.Send(Other, "WAIT 90 CROSS 28R");
        room.Send(Other, "WAIT 80 TAXI A D C 19R");
        IEnumerable<GroundNode> bars = RunwayHoldBars.SameSideBars(room.Layout, room.RunwayHere("28R"), room.Aircraft(Other).Position);
        Assert.Equal(bars.Select(bar => bar.Position).Order(ByPlace), Entries(room).Select(entry => entry.At).Order(ByPlace));
    }

    private static readonly Comparer<LatLon> ByPlace = Comparer<LatLon>.Create((a, b) => (a.Lat, a.Lon).CompareTo((b.Lat, b.Lon)));

    /// <summary>Beside the bar at D, the route it is to take crosses at E.</summary>
    [Theory]
    [InlineData("WAIT 90 TAXI C E B 1L CROSS 28R", "HS 28R@D", 0)]
    [InlineData("WAIT 90 TAXI C E B 1L, CROSS 28R", "HS 28R@D", 0)]
    [InlineData("TAXI C E B 1L CROSS 28R HS 28R@D", null, 20)]
    public void ACrossingOnANewRoute_HeldShortAtTheBarBeside_CountsAtTheOthers(string command, string? holdShort, int reactionSeconds)
    {
        if (StagedFor(afterAnExit: true) is not { } room)
        {
            return;
        }

        SetRunDelay(room, reactionSeconds);
        room.Send(Other, command);
        if (holdShort is not null)
        {
            Assert.Equal(["D"], TaxiwaysOf(room));
            room.Send(Other, holdShort);
        }

        List<string?> taxiways = TaxiwaysOf(room);
        Assert.Contains("E", taxiways);
        Assert.DoesNotContain("D", taxiways);
    }

    /// <summary>A CROSS ahead of the taxi in its block is carried onto the new route; one in a block of its own is for the present one.</summary>
    [Theory]
    [InlineData("WAIT 90 CROSS 28R, TAXI A D C 19R", true)]
    [InlineData("WAIT 90 CROSS 28R; TAXI A D C 19R", false)]
    public void ACrossingAheadOfTheTaxi_CountsWhereTheNewRouteCrosses_WhenGivenInItsBlock(string command, bool counts)
    {
        if (StagedFor(afterAnExit: false) is not { } room)
        {
            return;
        }

        room.Send(Other, command);
        Assert.Equal(counts, TaxiwaysOf(room).Contains("D"));
        room.Send(Other, "HS 28R@E");
        List<string?> taxiways = TaxiwaysOf(room);
        Assert.Equal(counts, taxiways.Contains("D"));
        Assert.DoesNotContain("E", taxiways);
    }

    /// <summary>Held short of 28L, a CROSS behind a RES is for that bar, and 28R lies beyond it.</summary>
    [Fact]
    public void ABareCrossingBehindARes_IsForTheNextBar_AndStaysWithAHoldShortOfTheOneBeyond()
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState other = CrosserBefore28R(room, 30);
        Assert.True(room.TickUntil(() => other.Phases?.CurrentPhase is HoldingShortPhase, 60), State(room));
        Assert.Contains("28L", ((HoldingShortPhase)other.Phases!.CurrentPhase!).HoldShort.TargetName, StringComparison.Ordinal);
        room.Send(Other, "WAIT 4 RES, CROSS");
        Assert.Empty(Entries(room));
        room.Send(Other, "HS 28R");
        Assert.Contains("CROSS", Payload(room), StringComparison.Ordinal);
        Assert.True(room.TickUntil(() => other.Phases?.CurrentPhase is CrossingRunwayPhase, 30), State(room));
        Assert.True(room.TickUntil(() => other.Phases?.CurrentPhase is HoldingShortPhase, 120), State(room));
        Assert.Contains("28R", ((HoldingShortPhase)other.Phases!.CurrentPhase!).HoldShort.TargetName, StringComparison.Ordinal);
        Assert.Equal(0, room.TimesSaid(Other, CouldNotApply));
    }

    /// <summary>The route crosses at D, so the hold short at E is told once, though more than one block got it.</summary>
    [Theory]
    [InlineData("TAXI A D C 19R; CROSS 28R")]
    [InlineData("TAXI A D C 19R|WAIT 7 CROSS 28R")]
    [InlineData("TAXI A D C 19R|WAIT 7 TAXI A D C 19R")]
    public void AHoldShortInSeveralBlocks_NotOnTheRoute_IsWarnedOfOnce(string command)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        PutAt(room, NoRoute);
        GiveForLater(room, command);
        room.Send(Other, "HS 28R@E");
        Assert.Equal(2, Payloads(room).Split("HS 28R@E").Length - 1);
        List<string> warnings = WarningsIn(room);
        AircraftState other = room.Aircraft(Other);
        Assert.True(room.TickUntil(() => other.DeferredDispatches.Count == 0, 10), State(room));
        if (command.Contains(';'))
        {
            SfoDepartureRoom.PutBefore(other, BarAhead(other)!, 5);
        }

        Assert.True(room.TickUntil(() => other.Queue.Blocks.TrueForAll(block => block.IsApplied), 120), State(room));
        Assert.Equal(0, room.TimesSaid(Other, CouldNotApply));
        Assert.Single(warnings, IsNotApplied);
    }

    /// <summary>
    /// No text says a remark with a comma in it, so the block cannot be written anew. What the taxi would do without its hold short is worse
    /// than no taxi: it goes with the crossing, and the warning names both.
    /// </summary>
    [Theory]
    [InlineData("WAIT 90 TAXI E 19R, CROSS 28R, SAY ONE", "HS 28R@E")]
    [InlineData("WAIT 90 CROSS 28R, TAXI E 19R, SAY ONE", "HS 28R@E")]
    [InlineData("WAIT 90 TAXI E 19R, CROSS 28R, SAY ONE", "HS 28R")]
    [InlineData("AT E TAXI E 19R, CROSS 28R, SAY ONE", "HS 28R@E")]
    [InlineData("AT E CROSS 28R, TAXI E 19R, SAY ONE", "HS 28R@E")]
    public void ATaxiThatCannotBeWrittenAnew_GoesWithItsCrossing(string command, string holdShort)
    {
        if (StagedFor(afterAnExit: false) is not { } room)
        {
            return;
        }

        AircraftState other = room.Aircraft(Other);
        CompoundCommand typed = CommandParser.ParseCompound(command).Value!;
        List<ParsedBlock> blocks = typed.Blocks.ConvertAll(block =>
            block with
            {
                Commands = block.Commands.ConvertAll(given => given is SayCommand ? new SayCommand("ONE, TWO") : given),
            }
        );
        DispatchContext ctx = room.Engine.BuildDispatchContext(other, isScenarioScripted: false, isControllerAi: false, facilityHint: null);
        Assert.True(CommandDispatcher.DispatchCompound(new CompoundCommand(blocks), other, ctx).Success);

        List<string> warnings = WarningsIn(room);
        room.Send(Other, holdShort);
        string left = Payloads(room) + string.Concat(other.Queue.Blocks.Where(block => !block.IsApplied).Select(block => block.Description));
        Assert.EndsWith("SAY ONE, TWO", left, StringComparison.Ordinal);
        Assert.DoesNotContain("TAXI", left, StringComparison.Ordinal);
        Assert.DoesNotContain("CROSS", left, StringComparison.Ordinal);
        room.TickUntil(() => false, 1);
        string warning = Assert.Single(warnings, given => given.Contains("Cancelled whole", StringComparison.Ordinal));
        Assert.Contains("TAXI E", warning, StringComparison.Ordinal);
        Assert.Contains("CROSS 28R", warning, StringComparison.Ordinal);
    }

    /// <summary>On E short of both parallels, its route across 28R at E; or beside the bar at D after an exit there.</summary>
    internal static SfoDepartureRoom? StagedFor(bool afterAnExit)
    {
        if (Load("SFO", null) is not { } room)
        {
            return null;
        }

        if (afterAnExit)
        {
            HoldsAfterItsExitAtD(room);
        }
        else
        {
            CrosserBefore28R(room, 60);
        }

        return room;
    }

    /// <summary>It stands on D between the parallels after its exit from 28L, facing 28R.</summary>
    private static void HoldsAfterItsExitAtD(SfoDepartureRoom room)
    {
        AircraftState other = room.Aircraft(Other);
        RunwayInfo runway = room.RunwayHere("28R");
        GroundNode bar = room
            .Layout.Nodes.Values.Where(node => RunwayOccupancy.IsBarOf(room.Layout, node.Id, runway))
            .Where(node => node.Edges.Exists(edge => edge.MatchesTaxiway("D")))
            .MinBy(node => GeoMath.SignedCrossTrackDistanceNm(node.Position, GateTraffic.PointAlong(runway, 0), runway.TrueHeading))!;
        other.Ground.Layout = room.Layout;
        other.TrueHeading = new TrueHeading(runway.TrueHeading.Degrees + 90);
        other.TrueTrack = other.TrueHeading;
        other.Position = GeoMath.ProjectPoint(bar.Position, other.TrueHeading.ToReciprocal(), 100 / GeoMath.FeetPerNm);
        StartPhase(room, other, "28L", new HoldingAfterExitPhase("28L", "D", bar.Id, null));
        other.Ground.AssignedTaxiRoute = null;
        other.Ground.CurrentTaxiway = "D";
    }

    internal static List<string?> TaxiwaysOf(SfoDepartureRoom room) => [.. Entries(room).Select(entry => TaxiwayOf(room, entry))];

    private static string? TaxiwayOf(SfoDepartureRoom room, ClearedRunwayEntry entry) =>
        RunwayHoldBars.BarTaxiwayName(
            RunwayHoldBars.SameSideBars(room.Layout, room.RunwayHere("28R"), room.Aircraft(Other).Position).Single(bar => bar.Position == entry.At)
        );

    /// <summary>A bare taxi clears the crossing only for a person in a room with an RPO, now and for later.</summary>
    [Theory]
    [InlineData("TAXI E 19R", true, false, false)]
    [InlineData("TAXIAUTO 19R", true, false, false)]
    [InlineData("TAXI E 19R", false, false, true)]
    [InlineData("TAXIAUTO 19R", false, false, true)]
    [InlineData("TAXI E 19R", false, true, false)]
    [InlineData("TAXI E 19R CROSS 28R", true, false, true)]
    [InlineData("TAXI E 19R CROSS 28R", false, true, true)]
    [InlineData("TAXI E 19R, CROSS", true, false, true)]
    [InlineData("RES", true, false, true)]
    public void ATaxiForLaterAtTheBar_CountsWhereItClearsTheCrossing(string command, bool solo, bool byControllerAi, bool counts)
    {
        if (Load("SFO", null) is not { } room)
        {
            return;
        }

        AircraftState other = HoldingAtItsBar(room);
        room.Engine.Scenario!.SoloTrainingMode = solo;
        CompoundCommand given = CommandParser.ParseCompound($"WAIT 90 {command}").Value!;
        DispatchContext ctx = room.Engine.BuildDispatchContext(other, byControllerAi, byControllerAi, facilityHint: null);
        Assert.True(CommandDispatcher.DispatchCompound(given, other, ctx).Success);
        Assert.Equal(byControllerAi, Assert.Single(other.DeferredDispatches).IsControllerAi);
        Assert.Equal(counts, Entries(room).Count > 0);

        room.Send(Other, "HS 28R");
        Assert.Empty(Entries(room));
        Assert.EndsWith(", HS 28R", Payload(room), StringComparison.Ordinal);
    }
}
