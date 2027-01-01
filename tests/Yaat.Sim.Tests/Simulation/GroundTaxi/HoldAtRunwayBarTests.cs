using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A <c>HOLD</c> and a <c>CROSS</c> at a runway bar, on SFO's taxiway F at 1L: the newest instruction counts. A CROSS of the runway the
/// aircraft is held at ends the HOLD and the aircraft crosses at once; a delayed one given before the HOLD leaves it standing.
/// </summary>
public sealed partial class HoldAtRunwayBarTests(ITestOutputHelper output)
{
    private const string Callsign = "UAL512";
    private const string Lead = "UAL900";
    private const string AircraftType = "B738";
    private const int ReachBudgetSeconds = 300;
    private const int CrossBudgetSeconds = 120;

    /// <summary>How the aircraft came to stand at the bar.</summary>
    public enum At
    {
        OnItsTaxi,
        RouteEndedThere,
        NoRoute,
        StandingWithNoHold,
    }

    public static TheoryData<At, string> ReleasingCrosses()
    {
        var rows = new TheoryData<At, string>();
        foreach (At at in Enum.GetValues<At>())
        {
            // With no hold short to release, a bare CROSS has no runway to be for.
            if (at != At.StandingWithNoHold)
            {
                rows.Add(at, "CROSS");
            }

            rows.Add(at, "CROSS 1L");
            rows.Add(at, "CROSS 19R");
            rows.Add(at, "CROSS 1L EXP");
        }

        rows.Add(At.OnItsTaxi, "CROSS 1L 1R");
        rows.Add(At.OnItsTaxi, "CROSS 1L HS 1R");
        return rows;
    }

    [Theory]
    [MemberData(nameof(ReleasingCrosses))]
    public void CrossOfTheHeldRunway_EndsTheHoldAndCrosses(At at, string cross)
    {
        if (HeldAtTheBar(at) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "HOLD");
        Tick(ground, 3);
        Send(ground, cross);

        Assert.Null(aircraft.Ground.Hold);
        AssertCrosses(ground, aircraft);
    }

    /// <summary>Held after its exit farther from the bar than its own length, the aircraft taxis to the bar and across with the CROSS.</summary>
    [Fact]
    public void CrossFromFartherThanItsLength_EndsTheHoldAndCrosses()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return;
        }

        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(ground.Layout);
        (LatLon from, LatLon bar) = (crossing.ApproachNode.Position, crossing.ApproachBar.Position);
        Assert.True(GeoMath.DistanceNm(from, bar) * GeoMath.FeetPerNm > AircraftLength.ResolveFt(AircraftType), "within its length of the bar");
        (GroundNode, TrueHeading) start = (crossing.ApproachNode, new TrueHeading(GeoMath.BearingTo(from, bar)));
        AircraftState aircraft = SfoGroundHarness.SpawnAt(ground, Callsign, AircraftType, start, new HoldingAfterExitPhase());
        aircraft.Ground.CurrentTaxiway = SfoGroundHarness.CrossingTaxiway;
        Send(ground, "HOLD");
        Tick(ground, 3);
        Send(ground, "CROSS 1L");

        Assert.IsType<TaxiingPhase>(aircraft.Phases?.CurrentPhase);
        AssertCrosses(ground, aircraft);
    }

    /// <summary>Stopped in its crossing by a HOLD, short of the line or on the runway, the aircraft goes on with a CROSS of that runway.</summary>
    [Theory]
    [InlineData(false, "CROSS")]
    [InlineData(false, "CROSS 1L")]
    [InlineData(false, "CROSS 19R EXP")]
    [InlineData(false, "CROSS 1L 1R")]
    [InlineData(true, "CROSS")]
    [InlineData(true, "CROSS 1L")]
    public void CrossOfTheRunwayBegun_EndsTheHold(bool onTheRunway, string cross)
    {
        if (StoppedInTheCrossing(At.OnItsTaxi, onTheRunway) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, cross);

        Assert.Null(aircraft.Ground.Hold);
        Assert.Equal(cross.Contains("EXP", StringComparison.Ordinal), ((CrossingRunwayPhase)aircraft.Phases!.CurrentPhase!).IsExpedited);
        Assert.Equal(cross.Contains("1R", StringComparison.Ordinal), NextBar(aircraft).IsCleared);
        AssertCrosses(ground, aircraft);
    }

    [Theory]
    [InlineData("CROSS")]
    [InlineData("CROSS 1L")]
    public void CrossOfTheRunwayBegunFromARouteEnd_EndsTheHold(string cross)
    {
        if (StoppedInTheCrossing(At.NoRoute, onTheRunway: true) is not { } staged)
        {
            return;
        }

        Send(staged.Ground, cross);

        Assert.Null(staged.Aircraft.Ground.Hold);
        AssertCrosses(staged.Ground, staged.Aircraft);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CrossOfAnotherRunway_KeepsTheHold(bool crossingBegun)
    {
        if ((crossingBegun ? StoppedInTheCrossing(At.OnItsTaxi, onTheRunway: false) : HeldAtTheBar(At.OnItsTaxi)) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "HOLD");
        Send(ground, "CROSS 1R");

        AssertStays(ground, aircraft, 20);
        Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);
    }

    /// <summary>
    /// A RES to an aircraft on its own taxi under a HOLD ends the HOLD and crosses, unless it carries an HS of the runway held at; an HS
    /// leaves the HOLD standing and the aircraft at the bar.
    /// </summary>
    [Theory]
    [InlineData(false, "RES", true)]
    [InlineData(false, "RES CROSS 1L", true)]
    [InlineData(false, "RES CROSS 1R HS 1L", false)]
    [InlineData(false, "HS 1L", false)]
    [InlineData(false, "CROSS 1R HS 1L", false)]
    [InlineData(true, "RES", true)]
    [InlineData(true, "RES CROSS 1L", true)]
    public void AResumeOnItsOwnTaxi_CrossesUnlessItHoldsShort(bool crossingBegun, string command, bool crosses)
    {
        if ((crossingBegun ? StoppedInTheCrossing(At.OnItsTaxi, onTheRunway: false) : HeldAtTheBar(At.OnItsTaxi)) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "HOLD");
        Send(ground, command);

        bool resumes = command.StartsWith("RES", StringComparison.Ordinal);
        Assert.Equal(resumes ? null : HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);
        if (crosses)
        {
            AssertCrosses(ground, aircraft);
        }
        else
        {
            AssertStays(ground, aircraft, 20);
        }
    }

    [Fact]
    public void HoldInTheBlockOfTheCross_Stands()
    {
        if (HeldAtTheBar(At.OnItsTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "CROSS 1L, HOLD");

        AssertStays(ground, aircraft, 20);
        Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);
        Send(ground, "RES");
        AssertCrosses(ground, aircraft);
    }

    [Fact]
    public void HoldChainedBehindTheCross_StandsOnceAcross()
    {
        if (HeldAtTheBar(At.OnItsTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "CROSS 1L; HOLD");

        AssertCrosses(ground, aircraft);
        Tick(ground, 20);
        Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);
        Assert.True(aircraft.GroundSpeed < SfoGroundHarness.StationarySpeedKts, $"rolling at {aircraft.GroundSpeed:F1} kt");
    }

    [Fact]
    public void AGiveWay_CarriesAcrossTheCross()
    {
        if (HeldAtTheBar(At.OnItsTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        SfoGroundHarness.SpawnAtSpot(ground, Lead, AircraftType, "1");
        Send(ground, $"GIVEWAY {Lead}");
        Send(ground, "CROSS 1L");

        Assert.Equal(HoldKind.GiveWay, aircraft.Ground.Hold?.Kind);
    }

    /// <summary>LUAW and CTO are newer than the HOLD as before: the line-up is not kept at the bar by it.</summary>
    [Theory]
    [InlineData("LUAW")]
    [InlineData("CTO")]
    public void ALineUpClearance_GoesOn(string clearance)
    {
        if (HeldAtTheBar(At.RouteEndedThere) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "HOLD");
        Send(ground, clearance);
        Tick(ground, 5);

        Assert.IsNotType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
    }

    public static TheoryData<At, bool> DelayedCrosses()
    {
        var rows = new TheoryData<At, bool>();
        foreach (At at in new[] { At.OnItsTaxi, At.RouteEndedThere, At.NoRoute })
        {
            rows.Add(at, false);
            rows.Add(at, true);
        }

        return rows;
    }

    /// <summary>The delayed CROSS comes due under a later HOLD: the clearance is given, the HOLD stands, and the RES starts the crossing.</summary>
    [Theory]
    [MemberData(nameof(DelayedCrosses))]
    public void ADelayedCrossGivenBeforeTheHold_LeavesItStanding(At at, bool restored)
    {
        if (HeldAtTheBar(at) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "WAIT 30 CROSS 1L");
        Tick(ground, 10);
        Send(ground, "HOLD");
        Tick(ground, 10);
        if (restored)
        {
            (ground, aircraft) = Restored(ground);
        }

        Tick(ground, 20);
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(hold.HoldShort.IsCleared, "the delayed CROSS gave no clearance");
        Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);
        AssertStays(ground, aircraft, 10);

        Send(ground, "RES");
        AssertCrosses(ground, aircraft);
    }

    /// <summary>A CROSS queued on a condition before the HOLD is no newer than the HOLD when its condition is met.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AQueuedCrossGivenBeforeTheHold_LeavesItStanding(bool restored)
    {
        if (HeldAtTheBar(At.OnItsTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "HOLD; WAIT 30; CROSS 1L");
        Tick(ground, 5);
        Assert.Contains(aircraft.Queue.Blocks, static block => !block.IsApplied);
        Send(ground, "HOLD");
        if (restored)
        {
            (ground, aircraft) = Restored(ground);
        }

        Tick(ground, 40);
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(hold.HoldShort.IsCleared, "the queued CROSS gave no clearance");
        Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);
    }

    [Theory]
    [InlineData("WAIT 30 CROSS 1L")]
    [InlineData("WAIT 30; CROSS 1L")]
    public void ADelayedCrossGivenAfterTheHold_EndsIt(string delayed)
    {
        if (HeldAtTheBar(At.OnItsTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "HOLD");
        Send(ground, delayed);
        AssertStays(ground, aircraft, 28);
        Tick(ground, 4);

        Assert.Null(aircraft.Ground.Hold);
        AssertCrosses(ground, aircraft);
    }

    /// <summary>Both still in the pilot's reaction delay, the one typed last counts, whichever applies to the other's wait.</summary>
    [Theory]
    [InlineData("CROSS 1L", "HOLD", true)]
    [InlineData("HOLD", "CROSS 1L", false)]
    public void InTheReactionDelay_TheLaterTypedCounts(string first, string second, bool holds)
    {
        if (HeldAtTheBar(At.OnItsTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Delay(ground, 5);
        Send(ground, first);
        Tick(ground, 1);
        Send(ground, second);
        Tick(ground, 8);

        Assert.Equal(holds ? HoldKind.HoldPosition : null, aircraft.Ground.Hold?.Kind);
        if (holds)
        {
            AssertStays(ground, aircraft, 10);
        }
        else
        {
            AssertCrosses(ground, aircraft);
        }
    }

    /// <summary>A CROSS still waiting out its delay when a HOLD applies at once does not end that HOLD.</summary>
    [Fact]
    public void ACrossInTheReactionDelayAsTheHoldApplies_LeavesItStanding()
    {
        if (HeldAtTheBar(At.OnItsTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Delay(ground, 5);
        Send(ground, "CROSS 1L");
        Delay(ground, 0);
        Tick(ground, 2);
        Send(ground, "HOLD");
        Tick(ground, 8);

        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(hold.HoldShort.IsCleared, "the CROSS gave no clearance");
        Assert.Equal(HoldKind.HoldPosition, aircraft.Ground.Hold?.Kind);
        Send(ground, "CROSS 1L");
        AssertCrosses(ground, aircraft);
    }

    /// <summary>A CROSS behind the HOLD in its own transmission is newer than the HOLD.</summary>
    [Fact]
    public void ACrossBehindTheHoldInItsTransmission_EndsIt()
    {
        if (HeldAtTheBar(At.OnItsTaxi) is not { } staged)
        {
            return;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "HOLD; WAIT 10; CROSS 1L");
        AssertStays(ground, aircraft, 8);
        Tick(ground, 6);

        Assert.Null(aircraft.Ground.Hold);
        AssertCrosses(ground, aircraft);
    }

    private static void Delay(SfoGround ground, int seconds)
    {
        ground.Engine.Scenario!.CommandRunDelayMinSeconds = seconds;
        ground.Engine.Scenario.CommandRunDelayMaxSeconds = seconds;
    }

    private (SfoGround Ground, AircraftState Aircraft)? HeldAtTheBar(At at)
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        SfoCrossing crossing = SfoGroundHarness.ResolveSfoCrossing(ground.Layout);
        var across = new TrueHeading(GeoMath.BearingTo(crossing.ApproachNode.Position, crossing.ApproachBar.Position));
        if (at is At.NoRoute or At.StandingWithNoHold)
        {
            var bar = new HoldShortPoint
            {
                NodeId = crossing.ApproachBar.Id,
                Reason = HoldShortReason.RunwayCrossing,
                TargetName = SfoGroundHarness.CrossingRunway,
            };
            AircraftState standing = SfoGroundHarness.SpawnAt(
                ground,
                Callsign,
                AircraftType,
                (crossing.ApproachBar, across),
                at == At.NoRoute ? new HoldingShortPhase(bar, HoldShortArrival.HeldShort) : new HoldingInPositionPhase()
            );
            standing.Ground.CurrentTaxiway = SfoGroundHarness.CrossingTaxiway;
            return (ground, standing);
        }

        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            ground,
            Callsign,
            AircraftType,
            (crossing.ApproachNode, across),
            new HoldingInPositionPhase()
        );
        Send(ground, at == At.OnItsTaxi ? "TAXI F 28L" : "TAXI F 1L");
        int heldAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () => (aircraft.Phases?.CurrentPhase is HoldingShortPhase) && (aircraft.GroundSpeed < SfoGroundHarness.StationarySpeedKts),
            ReachBudgetSeconds,
            null
        );
        Assert.True(heldAt > 0, $"never held short of 1L: {aircraft.Phases?.CurrentPhase?.Name}");
        Assert.True(SfoGroundHarness.HoldShortMatches(((HoldingShortPhase)aircraft.Phases!.CurrentPhase!).HoldShort, "1L"));
        Assert.Equal(at == At.RouteEndedThere, aircraft.Ground.AssignedTaxiRoute!.IsComplete);
        return (ground, aircraft);
    }

    /// <summary>The aircraft in its crossing of 1L, stopped there by a HOLD before it rolled, or with its nose past the line.</summary>
    private (SfoGround Ground, AircraftState Aircraft)? StoppedInTheCrossing(At at, bool onTheRunway)
    {
        if (HeldAtTheBar(at) is not { } staged)
        {
            return null;
        }

        (SfoGround ground, AircraftState aircraft) = staged;
        Send(ground, "CROSS 1L");
        var oneLeft = RunwayIdentifier.Parse("1L");
        int begunAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
                (aircraft.Phases?.CurrentPhase is CrossingRunwayPhase)
                && (!onTheRunway || FollowingPhase.IsInsideRunway(aircraft, ground.Layout, oneLeft)),
            CrossBudgetSeconds,
            null
        );
        Assert.True(begunAt > 0, $"never in the crossing: {aircraft.Phases?.CurrentPhase?.Name}");
        Send(ground, "HOLD");
        Tick(ground, 15);
        Assert.IsType<CrossingRunwayPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(aircraft.GroundSpeed < SfoGroundHarness.StationarySpeedKts, $"rolling at {aircraft.GroundSpeed:F1} kt");
        return (ground, aircraft);
    }

    private static HoldShortPoint NextBar(AircraftState aircraft) =>
        aircraft.Ground.AssignedTaxiRoute!.HoldShortPoints.First(static bar => SfoGroundHarness.HoldShortMatches(bar, "1R"));

    private (SfoGround Ground, AircraftState Aircraft) Restored(SfoGround ground)
    {
        StateSnapshotDto snapshot = ground.Engine.CaptureSnapshot();
        SfoGround restored = Assert.IsType<SfoGround>(SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off));
        restored.Engine.RestoreFromSnapshot(snapshot);
        return (restored, Assert.IsType<AircraftState>(restored.Engine.FindAircraft(Callsign)));
    }

    private static void Tick(SfoGround ground, int seconds)
    {
        for (int second = 0; second < seconds; second++)
        {
            ground.Engine.TickOneSecond();
        }
    }

    private static void AssertStays(SfoGround ground, AircraftState aircraft, int seconds)
    {
        LatLon from = aircraft.Position;
        Tick(ground, seconds);
        double movedFt = GeoMath.DistanceNm(from, aircraft.Position) * GeoMath.FeetPerNm;
        Assert.True(movedFt < 1.0, $"moved {movedFt:F0} ft under the HOLD, now {aircraft.Phases?.CurrentPhase?.Name}");
    }

    /// <summary>Ticks until the aircraft is on 1L, then until it is off it again with its crossing done.</summary>
    private void AssertCrosses(SfoGround ground, AircraftState aircraft)
    {
        RunwayInfo oneLeft = SfoGroundHarness.Runway("1L");
        bool wasOn = false;
        int acrossAt = SfoGroundHarness.TickUntil(
            ground.Engine,
            () =>
            {
                bool on = RunwayOccupancy.IsOnPavement(aircraft, oneLeft);
                wasOn |= on;
                return wasOn && !on && (aircraft.Phases?.CurrentPhase is not CrossingRunwayPhase);
            },
            CrossBudgetSeconds,
            null
        );
        output.WriteLine($"across at +{acrossAt}s: {aircraft.Phases?.CurrentPhase?.Name}");
        Assert.True(acrossAt > 0, $"never across 1L (on it: {wasOn}): {aircraft.Phases?.CurrentPhase?.Name}, hold {aircraft.Ground.Hold?.Kind}");
    }

    private void Send(SfoGround ground, string command)
    {
        CommandResult result = ground.Engine.SendCommand(Callsign, command);
        output.WriteLine($"{command} -> {result.Success} {result.Message}");
        Assert.True(result.Success, $"'{command}' was refused: {result.Message}");
    }
}
