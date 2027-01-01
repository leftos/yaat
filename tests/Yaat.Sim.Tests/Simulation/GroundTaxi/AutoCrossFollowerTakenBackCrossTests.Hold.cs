using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>The follower with an unused crossing of 1L told HOLD, HS, RES or to cross a second runway.</summary>
public sealed partial class AutoCrossFollowerTakenBackCrossTests
{
    private const string RequestTaxi = "unable, request taxi instructions";

    /// <summary>Where the follower's crossing of 1L stands when a HOLD ends its follow.</summary>
    public enum Ended
    {
        ClearedAtTheBar,
        NotClearedAtTheBar,
        CrossingBegun,
    }

    /// <summary>A second runway joins the follow's clearance with the crossing of the first still unused.</summary>
    [Theory]
    [InlineData("CROSS 1R")]
    [InlineData("CROSS 1L 1R")]
    [InlineData("RES CROSS 1R")]
    [InlineData("RES CROSS 1L 1R")]
    public void ASecondRunwayWaitingForTheLead_IsCrossedWithoutStopping(string command)
    {
        if (WaitingAtOneLeft(Crossing.Typed, AutoCrossRunwayMode.Off) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, command);

        Assert.Single(follower.Phases!.Phases.Skip(follower.Phases.CurrentIndex).OfType<CrossingRunwayPhase>());
        AssertGetsOn(ground, follower, "1L", StageBudgetSeconds);
        AssertGetsOnOneRightCleared(ground, follower);
    }

    /// <summary>A clearance of the runway it waits at again changes nothing: it goes on waiting, then crosses.</summary>
    [Theory]
    [InlineData("CROSS")]
    [InlineData("CROSS 1L")]
    [InlineData("RES")]
    [InlineData("RES CROSS 1L")]
    public void TheSameRunwayWaitingForTheLead_GoesOnWaiting(string command)
    {
        if (WaitingAtOneLeft(Crossing.Typed, AutoCrossRunwayMode.Off) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, command);
        ground.Engine.TickOneSecond();

        AssertWaitsForItsLead(follower);
        AssertGetsOn(ground, follower, "1L", StageBudgetSeconds);
    }

    [Theory]
    [InlineData("CROSS 28R")]
    [InlineData("CROSS 1R 28R")]
    [InlineData("CROSS 28R HS 1L")]
    [InlineData("RES CROSS 1L 28R")]
    public void ARunwayOffTheWayWaitingForTheLead_RefusesTheWhole(string command)
    {
        if (WaitingAtOneLeft(Crossing.Typed, AutoCrossRunwayMode.Off) is not { } staged)
        {
            return;
        }

        AssertRefusedUntouched(staged.Ground, staged.Follower, command, $"unable, runway 28R is not on the route following {Leader}");
    }

    [Theory]
    [InlineData(Crossing.Typed, "HS 1L", false)]
    [InlineData(Crossing.Typed, "HS 1L", true)]
    [InlineData(Crossing.Chained, "HS 1L", false)]
    [InlineData(Crossing.Typed, "RES HS 1L", false)]
    public void HsUnderAHold_TakesTheCrossingBack(Crossing given, string holdShort, bool restored)
    {
        if (WaitingAtOneLeft(given, AutoCrossRunwayMode.Off) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        HoldAtTheBarFor(ground, follower);
        if (restored)
        {
            (ground, follower) = Restored(ground, AutoCrossRunwayMode.Off);
        }

        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);
        AssertSent(ground, Follower, holdShort);

        Assert.True(follower.Ground.IsToldToHoldShortOf(OneLeft));
        Assert.False(hold.HoldShort.IsCleared, "the hold short reads as cleared");
        Assert.False(hold.IsWaitingForLead, "the hold still waits for the lead, not for a clearance");
        Assert.True(Assert.IsType<HoldingInPositionPhase>(Assert.Single(Upcoming(follower))).EndsBrokenOffFollow);
        AssertRefusedUntouched(ground, follower, "RES", RequestTaxi);
        HoldWhileTheLeadPasses(ground, follower, hold);

        AssertSent(ground, Follower, "CROSS 1L");
        AssertEndsPastOneLeft(ground, follower);
    }

    /// <summary>The follow over, the aircraft crosses with no lead to wait for and rests beyond, with nothing left to resume.</summary>
    [Theory]
    [InlineData("RES", false)]
    [InlineData("RES", true)]
    [InlineData("RES CROSS 1L", false)]
    [InlineData("CROSS", false)]
    [InlineData("CROSS 1L", false)]
    [InlineData("CROSS 19R", true)]
    [InlineData("CROSS 1L EXP", false)]
    public void TheClearedCrossingUnderAHold_IsFlownOnAReleaseOrACross(string command, bool restored)
    {
        if (WaitingAtOneLeft(Crossing.Typed, AutoCrossRunwayMode.Off) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        HoldAtTheBarFor(ground, follower);
        if (restored)
        {
            (ground, follower) = Restored(ground, AutoCrossRunwayMode.Off);
        }

        AssertSent(ground, Follower, command);
        Assert.Null(follower.Ground.Hold);
        AssertEndsPastOneLeft(ground, follower);
    }

    [Fact]
    public void AFollowUnderAHoldAtAClearedBar_StillCrosses()
    {
        if (WaitingAtOneLeft(Crossing.Typed, AutoCrossRunwayMode.Off) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        HoldAtTheBarFor(ground, follower);
        AssertSent(ground, Follower, $"FOLLOWG {Leader}");

        Assert.Null(follower.Ground.Hold);
        AssertGetsOn(ground, follower, "1L", StageBudgetSeconds);
    }

    /// <summary>The follow's end took no crossing away here, since none was given: the CROSS builds it, whatever route the follow left.</summary>
    [Theory]
    [InlineData(true, "CROSS 1L")]
    [InlineData(true, "CROSS")]
    [InlineData(true, "CROSS 19R EXP")]
    [InlineData(false, "CROSS 1L")]
    [InlineData(false, "CROSS")]
    public void ACrossAtABarNotClearedUnderAHold_EndsPastTheRunway(bool routeUnfinished, string cross)
    {
        if ((routeUnfinished ? HeldBehindTheLead() : HeldAtOneLeftOnAStaleRoute()) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        HoldAtTheBarFor(ground, follower);
        AssertRefusedUntouched(ground, follower, "RES", RequestTaxi);
        AssertSent(ground, Follower, cross);

        Assert.Null(follower.Ground.Hold);
        AssertEndsPastOneLeft(ground, follower);
    }

    [Fact]
    public void ADelayedCrossToAFollowerToldToHoldSince_WaitsForTheRes()
    {
        if (HeldBehindTheLead() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertSent(ground, Follower, "WAIT 30 CROSS 1L");
        ground.Engine.TickOneSecond();
        HoldAtTheBarFor(ground, follower);
        for (int second = 0; second < 40; second++)
        {
            ground.Engine.TickOneSecond();
        }

        Assert.True(Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase).HoldShort.IsCleared);
        Assert.Equal(HoldKind.HoldPosition, follower.Ground.Hold?.Kind);
        AssertSent(ground, Follower, "RES");
        AssertEndsPastOneLeft(ground, follower);
    }

    /// <summary>
    /// Cleared across on its way and waiting at the bar with no crossing queued yet, the follower told HOLD goes on across with the RES,
    /// which the menu then offers.
    /// </summary>
    [Fact]
    public void AResAtABarReachedCleared_Crosses()
    {
        if (WaitingAtOneRightReachedCleared() is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        HoldAtTheBarFor(ground, follower);

        Assert.False(GroundCommandHandler.RefusesResumeTaxi(follower));
        AssertSent(ground, Follower, "RES");
        Assert.Null(follower.Ground.Hold);
        AssertGetsOnOneRight(ground, follower);
    }

    /// <summary>The follow over, the pilot names the runway a bare CROSS or RES takes it across.</summary>
    [Theory]
    [InlineData("RES", "resume taxi, cross runway one left")]
    [InlineData("CROSS", "cross runway one left")]
    public void OnceTheFollowHasEnded_TheRunwayIsNamed(string command, string spoken)
    {
        if (EndedByAHold(Ended.ClearedAtTheBar) is not { } staged)
        {
            return;
        }

        SetMode(staged.Ground, AutoCrossRunwayMode.Off, [new ActiveRunway("1L", ActiveRunwayUse.Both)]);
        CommandResult result = staged.Ground.Engine.SendCommand(Follower, command);

        Assert.True(result.Success, $"'{command}' was refused: {result.Message}");
        Assert.Equal(spoken, result.PilotReadback?.Speech.Tts);
    }

    /// <summary>A second runway named alone, and both once the crossing of the first has begun: no route leads to it.</summary>
    public static TheoryData<Ended, string> SecondRunways()
    {
        var rows = new TheoryData<Ended, string>();
        foreach (Ended ended in Enum.GetValues<Ended>())
        {
            string[] refused = ended == Ended.CrossingBegun ? ["CROSS 1R", "CROSS 1L 1R", "CROSS 1R HS 1L"] : ["CROSS 1R", "CROSS 1R HS 1L"];
            foreach (string cross in refused)
            {
                rows.Add(ended, cross);
                rows.Add(ended, $"RES {cross}");
            }
        }

        return rows;
    }

    [Theory]
    [MemberData(nameof(SecondRunways))]
    public void ASecondRunwayOnceTheFollowHasEnded_IsRefused(Ended ended, string command)
    {
        if (EndedByAHold(ended) is not { } staged)
        {
            return;
        }

        AssertRefusedUntouched(staged.Ground, staged.Follower, command, RequestTaxi);
    }

    /// <summary>Stopped by a HOLD in the crossing already begun, an HS of it is too late, and a CROSS or RES of it goes on.</summary>
    [Theory]
    [InlineData("CROSS")]
    [InlineData("CROSS 1L")]
    [InlineData("CROSS 1L HS 1R")]
    [InlineData("RES")]
    [InlineData("RES CROSS 1L")]
    public void TheCrossingBegunUnderAHold_GoesOn(string command)
    {
        if (EndedByAHold(Ended.CrossingBegun) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState follower) = staged;
        AssertRefusedUntouched(ground, follower, "HS 1L", "Already entered RWY 1L; use HOLD or issue a new TAXI");
        AssertRefusedUntouched(ground, follower, "RES HS 1L", "Already entered RWY 1L; use HOLD or issue a new TAXI");
        AssertSent(ground, Follower, command);

        Assert.Null(follower.Ground.Hold);
        AssertEndsPastOneLeft(ground, follower);
    }

    /// <summary>The follower gets on 1R, held at its bar at most for its lead to get ahead: a hold there is cleared from its first tick on.</summary>
    private static void AssertGetsOnOneRightCleared(SfoGround ground, AircraftState follower)
    {
        RunwayInfo oneRight = SfoGroundHarness.Runway("1R");
        Phase? before = null;
        int onAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
            {
                Phase? now = follower.Phases?.CurrentPhase;
                bool settled = ReferenceEquals(now, before);
                before = now;
                Assert.False(settled && (now is HoldingShortPhase { HoldShort.IsCleared: false }), "held short of 1R with no clearance");
                return RunwayOccupancy.IsOnPavement(follower, oneRight);
            },
            StageBudgetSeconds,
            null
        );
        Assert.True(onAt > 0, $"never got on 1R: {follower.Phases?.CurrentPhase?.Name}");
    }

    private (SfoGround Ground, AircraftState Follower)? EndedByAHold(Ended ended)
    {
        (SfoGround Ground, AircraftState Follower)? staged = ended switch
        {
            Ended.ClearedAtTheBar => WaitingAtOneLeft(Crossing.Typed, AutoCrossRunwayMode.Off),
            Ended.NotClearedAtTheBar => HeldBehindTheLead(),
            Ended.CrossingBegun => CrossingOneLeftOnAStaleRoute(),
            _ => throw new InvalidOperationException($"no staging for {ended}"),
        };
        if (staged is not { } at)
        {
            return null;
        }

        if (ended == Ended.CrossingBegun)
        {
            AssertSent(at.Ground, Follower, "HOLD");
            at.Ground.Engine.TickOneSecond();
            Assert.IsType<CrossingRunwayPhase>(at.Follower.Phases?.CurrentPhase);
        }
        else
        {
            HoldAtTheBarFor(at.Ground, at.Follower);
        }

        return at;
    }

    /// <summary>HOLD at the bar, which the aircraft is still at, in the same hold, seconds later.</summary>
    private void HoldAtTheBarFor(SfoGround ground, AircraftState follower)
    {
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(follower.Phases?.CurrentPhase);
        AssertSent(ground, Follower, "HOLD");
        for (int second = 0; second < 3; second++)
        {
            ground.Engine.TickOneSecond();
        }

        Assert.Same(hold, follower.Phases?.CurrentPhase);
    }

    private static List<Phase> Upcoming(AircraftState aircraft) => [.. aircraft.Phases!.Phases.Skip(aircraft.Phases.CurrentIndex + 1)];

    private void AssertRefusedUntouched(SfoGround ground, AircraftState follower, string command, string answer)
    {
        string before = StateOf(follower);
        CommandResult result = ground.Engine.SendCommand(Follower, command);
        Output.WriteLine($"{command} -> {result.Success} {result.Message}");

        Assert.False(result.Success, $"'{command}' was taken: {result.Message}");
        Assert.Equal(answer, result.Message);
        Assert.Equal(before, StateOf(follower));
    }

    /// <summary>The phases, the hold, the HOLD, the follow's clearances and every hold short, as text.</summary>
    private static string StateOf(AircraftState aircraft)
    {
        IEnumerable<string> phases = aircraft.Phases!.Phases.Select(static phase =>
        {
            string cleared = (phase is FollowingPhase follow) ? string.Join("/", follow.CrossingClearedRunways) : "";
            return $"{phase.GetHashCode()}:{phase.Name}{cleared}";
        });
        bool? cleared = (aircraft.Phases.CurrentPhase as HoldingShortPhase)?.HoldShort.IsCleared;
        List<HoldShortPoint> bars = aircraft.Ground.AssignedTaxiRoute?.HoldShortPoints ?? [];
        IEnumerable<string> route = bars.Select(static bar => $"{bar.NodeId}:{bar.Reason}:{bar.IsCleared}");
        return $"{aircraft.Phases.CurrentIndex} [{string.Join(", ", phases)}] cleared={cleared} hold={aircraft.Ground.Hold?.Kind} "
            + $"short=[{string.Join(", ", aircraft.Ground.RunwayHoldShorts.Select(static held => held.Runway))}] route=[{string.Join(", ", route)}]";
    }

    /// <summary>The aircraft crosses 1L and comes to rest off it, holding in position with nothing left for a RES.</summary>
    private static void AssertEndsPastOneLeft(SfoGround ground, AircraftState follower)
    {
        AssertGetsOn(ground, follower, "1L");
        int restAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (follower.Phases?.CurrentPhase is HoldingInPositionPhase) && (follower.GroundSpeed < SfoGroundHarness.StationarySpeedKts),
            CrossBudgetSeconds,
            null
        );
        Assert.True(restAt > 0, $"never at rest past 1L: {follower.Phases?.CurrentPhase?.Name}");
        Assert.False(RunwayOccupancy.IsOnPavement(follower, SfoGroundHarness.Runway("1L")), "at rest on 1L");
        CommandResult resumed = ground.Engine.SendCommand(Follower, "RES");
        Assert.False(resumed.Success, resumed.Message);
        Assert.Equal(RequestTaxi, resumed.Message);
    }
}
