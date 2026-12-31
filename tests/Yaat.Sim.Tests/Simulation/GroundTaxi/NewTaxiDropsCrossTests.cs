using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// A new TAXI drops every CROSS not given with it. A C172 from KOAK's JSX1 holds short of 28R on B; a CROSS releases the hold and,
/// before the aircraft moves, a TAXI arrives.
/// </summary>
public sealed class NewTaxiDropsCrossTests(ITestOutputHelper output) : ExitAtGArrivalTests(output)
{
    private const string Onward = "TAXI B W RWY 30";
    private const string ToTheBar = "TAXI C B W RWY 30";
    private const int StillHeldSeconds = 60;

    [Theory]
    [InlineData("CROSS 28R", "TAXI B W RWY 30")]
    [InlineData("CROSS 28R", "TAXIAUTO 30")]
    [InlineData("CROSS 28R", "RTAXI B W")]
    [InlineData("WAIT 30 CROSS 28R", "TAXI B W RWY 30")]
    public void Solo_TaxiWithoutTheCross_HoldsShort(string cross, string taxi)
    {
        if (HoldingAt28ROnB(solo: true) is not { } run)
        {
            return;
        }

        int bar = HeldNode(run);
        Send(run, cross);
        Send(run, taxi);

        AssertStaysShortOf(run, bar);
    }

    [Fact]
    public void Rpo_TaxiWithoutTheCross_ClearsTheStandingBarAlone()
    {
        if (HoldingAt28ROnB(solo: false) is not { } run)
        {
            return;
        }

        int bar = HeldNode(run);
        Send(run, "CROSS 28R 28L");
        CommandResult result = Send(run, Onward);

        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        Assert.Contains(route.HoldShortPoints, h => (h.NodeId == bar) && h.IsCleared);
        Assert.All(Crossings(route, "28L"), h => Assert.False(h.IsCleared, $"28L's bar #{h.NodeId} kept its CROSS"));
        Assert.Contains("(cross 28R/10L)", result.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BarsFurtherAlong_AreDropped(bool solo)
    {
        if (HoldingAt28ROnB(solo) is not { } run)
        {
            return;
        }

        Send(run, "CROSS 28R 28L");
        Send(run, Onward);

        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute);
        Assert.NotEmpty(Crossings(route, "28L"));
        Assert.All(Crossings(route, "28L"), h => Assert.False(h.IsCleared, $"28L's bar #{h.NodeId} kept its CROSS"));
    }

    [Theory]
    [InlineData("TAXI B W RWY 30 CROSS 28R")]
    [InlineData("CROSS 28R, TAXI B W RWY 30")]
    [InlineData("CROSS 28R; TAXI B W RWY 30")]
    [InlineData("TAXI B W RWY 30; CROSS 28R")]
    [InlineData("TAXI B W RWY 30, CROSS 28R")]
    [InlineData("CROSS 28R, TAXIAUTO 30")]
    [InlineData("CROSS 28R, RTAXI B W")]
    public void Solo_TheSameLineWithTheCross_Crosses(string line)
    {
        if (HoldingAt28ROnB(solo: true) is not { } run)
        {
            return;
        }

        Send(run, line);

        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
    }

    [Fact]
    public void Solo_ARefusedTaxi_DropsNothing()
    {
        if (HoldingAt28ROnB(solo: true) is not { } run)
        {
            return;
        }

        Send(run, "CROSS 28R");
        CommandResult refused = run.Engine.SendCommand(run.Aircraft.Callsign, "TAXI ZZ");
        Assert.False(refused.Success, refused.Message);

        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
    }

    [Theory]
    [InlineData("BEHIND N999 CROSS 28R")]
    [InlineData("AT B CROSS 28R")]
    public void Solo_AConditionalCrossStillQueued_IsDropped(string cross)
    {
        if (HoldingAt28ROnB(solo: true) is not { } run)
        {
            return;
        }

        AircraftState other = KoakGroundSpawn.C700AtJsx1(run.Engine, run.Layout, "N999");
        Output.WriteLine($"traffic {other.Callsign}");
        int bar = HeldNode(run);
        Send(run, cross);
        Send(run, Onward);

        Assert.Empty(run.Aircraft.DeferredDispatches);
        Assert.DoesNotContain(
            run.Aircraft.Queue.Blocks,
            b => !b.IsApplied && (b.SourceCommandText?.Contains("CROSS", StringComparison.Ordinal) == true)
        );
        AssertStaysShortOf(run, bar);
    }

    [Fact]
    public void Solo_ACrossStillInItsReactionDelay_IsDropped()
    {
        if (HoldingAt28ROnB(solo: true) is not { } run)
        {
            return;
        }

        run.Engine.Scenario!.CommandRunDelayMinSeconds = 5;
        run.Engine.Scenario.CommandRunDelayMaxSeconds = 5;
        int bar = HeldNode(run);
        Send(run, "CROSS 28R");
        Send(run, Onward);

        TickUntil(run, () => run.Aircraft.DeferredDispatches.Count == 0);
        AssertStaysShortOf(run, bar);
    }

    [Fact]
    public void Solo_AFollowsCrossing_IsDropped()
    {
        if (HoldingAt28ROnB(solo: true) is not { } run)
        {
            return;
        }

        KoakGroundSpawn.C700AtJsx1(run.Engine, run.Layout, "N999");
        int bar = HeldNode(run);
        Send(run, "FOLLOWG N999; CROSS 28R");
        Send(run, Onward);

        AssertStaysShortOf(run, bar);
    }

    [Theory]
    [InlineData("CROSS 28R")]
    [InlineData("CROSS")]
    [InlineData("CROSS 28R HS W")]
    [InlineData("CROSS 28R 28L")]
    [InlineData("CROSS 28R 28L HS W")]
    public void Solo_HeldAtTheBar_EveryFormOfCrossCountsForEveryTaxi(string cross)
    {
        foreach (string taxi in new[] { Onward, "TAXIAUTO 30", "RTAXI B W" })
        {
            if (HoldingAt28ROnB(solo: true) is not { } run)
            {
                return;
            }

            run.Aircraft.PendingPilotTransmissions.Clear();
            CommandResult result = Send(run, $"{cross}, {taxi}");

            Assert.Contains("(cross 28R/10L)", result.Message, StringComparison.Ordinal);
            string[] cleared = cross.Contains("28L", StringComparison.Ordinal) ? ["28R", "28L"] : ["28R"];
            AssertReadsEachCrossingOnce(run, cleared);
            AssertCrossesWithoutHolding(run, cleared);
        }
    }

    [Theory]
    [InlineData("TAXI B W RWY 30")]
    [InlineData("TAXIAUTO 30")]
    [InlineData("RTAXI B W")]
    public void Solo_ACrossNamingATaxiwayToo_CountsForTheRunway(string taxi)
    {
        if (HoldingAt28ROnB(solo: true, "TAXI C B W HS W RWY 30") is not { } run)
        {
            return;
        }

        Send(run, $"CROSS W 28R, {taxi}");

        AssertCrossesWithoutHolding(run, ["28R"]);
    }

    [Theory]
    [InlineData("CROSS 28R")]
    [InlineData("CROSS")]
    [InlineData("CROSS 28R HS W")]
    [InlineData("CROSS 28R 28L")]
    public void Solo_Rolling_EveryFormOfCrossClearsTheNewRoute(string cross)
    {
        foreach (string taxi in new[] { ToTheBar, "TAXIAUTO 30", "RTAXI C B W" })
        {
            if (RollingToward28R(solo: true) is not { } run)
            {
                return;
            }

            run.Aircraft.PendingPilotTransmissions.Clear();
            CommandResult result = Send(run, $"{cross}, {taxi}");

            Assert.DoesNotContain("not applied", result.Message, StringComparison.Ordinal);
            bool both = cross == "CROSS 28R 28L";
            string[] cleared = both ? ["28R", "28L"] : ["28R"];
            AssertReadsEachCrossingOnce(run, cleared);
            AssertCrossesWithoutHolding(run, cleared);
            if (!both)
            {
                Assert.True(HoldShortAnnotator.TargetMatches(TickToHoldShort(run).HoldShort.TargetName, "28L"), "28L was never cleared");
            }
        }
    }

    [Fact]
    public void Solo_Rolling_TwoBareCrosses_ClearTheNextTwoRunways()
    {
        if (RollingToward28R(solo: true) is not { } run)
        {
            return;
        }

        run.Aircraft.PendingPilotTransmissions.Clear();
        Send(run, $"CROSS, CROSS, {ToTheBar}");

        AssertReadsEachCrossingOnce(run, ["28R", "28L"]);
        AssertCrossesWithoutHolding(run, ["28R", "28L"]);
    }

    private const string Rejected = "rejected";

    /// <summary>A route stored on the landing rollout takes every form; with none stored only a CROSS of the parallel has a meaning.</summary>
    [Theory]
    [InlineData("CROSS 28L", "28L")]
    [InlineData("CROSS", "28R")]
    [InlineData("CROSS 28R 28L", "28R 28L")]
    [InlineData("CROSS 28L HS W", "28L")]
    [InlineData("CROSS W 28L", "28L")]
    public void Solo_OnTheRolloutWithAStoredTaxi_TheCrossClearsTheNewRoute(string cross, string cleared)
    {
        foreach (string taxi in new[] { RolloutTaxi, "TAXIAUTO 30" })
        {
            if (OnTheRollout() is not { } run)
            {
                return;
            }

            Send(run, "TAXI G C B W W1 HS W 30");
            Send(run, $"{cross}, {taxi}");

            AssertClearedAre(run, cleared);
        }
    }

    [Theory]
    [InlineData("CROSS 28L", RolloutTaxi, "28L")]
    [InlineData("CROSS 28L", "TAXIAUTO 30", "28L")]
    [InlineData("CROSS 28L", "RTAXI C B W", Rejected)]
    [InlineData("CROSS", RolloutTaxi, Rejected)]
    [InlineData("CROSS 28R 28L", RolloutTaxi, Rejected)]
    [InlineData("CROSS 28L HS W", RolloutTaxi, Rejected)]
    [InlineData("CROSS W 28L", RolloutTaxi, Rejected)]
    public void Solo_OnTheRolloutWithNoTaxi_OnlyACrossOfTheParallelCounts(string cross, string taxi, string cleared)
    {
        if (OnTheRollout() is not { } run)
        {
            return;
        }

        if (cleared == Rejected)
        {
            CommandResult refused = run.Engine.SendCommand(Callsign, $"{cross}, {taxi}");
            Assert.False(refused.Success, refused.Message);
            Assert.Null(run.Aircraft.ActiveOrStoredTaxiRoute);
            return;
        }

        Send(run, $"{cross}, {taxi}");

        AssertClearedAre(run, cleared);
    }

    private const string RolloutTaxi = "TAXI G C B W W1 30";

    private Run? OnTheRollout() => ArriveAs(Type, static r => (r.Aircraft.Phases?.CurrentPhase is LandingPhase) && r.Aircraft.IsOnGround);

    private void AssertClearedAre(Run run, string cleared)
    {
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.ActiveOrStoredTaxiRoute);
        Output.WriteLine(string.Join(", ", route.HoldShortPoints.Select(static h => $"{h.TargetName} {h.Reason} cleared={h.IsCleared}")));
        foreach (string runway in new[] { "28R", "28L" })
        {
            Assert.NotEmpty(Crossings(route, runway));
            bool expected = cleared.Contains(runway, StringComparison.Ordinal);
            Assert.All(Crossings(route, runway), h => Assert.Equal(expected, h.IsCleared));
        }
    }

    [Fact]
    public void Solo_Rolling_ARunwayTheNewRouteDoesNotCross_IsPassedOver()
    {
        if (RollingToward28R(solo: true) is not { } run)
        {
            return;
        }

        CommandResult result = Send(run, "CROSS 28R, TAXI C HS B");

        Assert.DoesNotContain("not applied", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Assert.IsType<TaxiRoute>(run.Aircraft.Ground.AssignedTaxiRoute).HoldShortPoints, h => h.IsCleared);
    }

    [Fact]
    public void Solo_AnExplicitHoldShortInTheTaxi_WinsOverTheCross()
    {
        if (RollingToward28R(solo: true) is not { } run)
        {
            return;
        }

        Send(run, "CROSS 28R, TAXI C B W HS 28R RWY 30");

        Assert.Contains(TickToHoldShort(run).HoldShort.NodeId, Bars(run, "28R", "B"));
    }

    [Theory]
    [InlineData("CROSS 28R 28L; TAXI B W RWY 30", false)]
    [InlineData("CROSS 28R 28L HS W; TAXI B W RWY 30", false)]
    [InlineData("CROSS 28R 28L HS W; TAXI B W RWY 30", true)]
    public void Solo_ATaxiInALaterBlock_KeepsTheRestOfTheCross(string line, bool restored)
    {
        if (HoldingAt28ROnB(solo: true) is not { } run)
        {
            return;
        }

        Send(run, line);
        if (restored)
        {
            run.Engine.RestoreFromSnapshot(run.Engine.CaptureSnapshot());
            run = run with { Aircraft = run.Engine.World.GetSnapshot().First(a => a.Callsign == Callsign) };
            Assert.Contains(run.Aircraft.Queue.Blocks, static b => !b.IsApplied);
        }

        AssertCrossesWithoutHolding(run, ["28R", "28L"]);
        Assert.DoesNotContain(run.Aircraft.Queue.Blocks, static b => !b.IsApplied);
    }

    [Fact]
    public void Solo_ACrossBehindAWait_CountsForTheTaxiBesideIt()
    {
        if (HoldingAt28ROnB(solo: true) is not { } run)
        {
            return;
        }

        Send(run, "WAIT 5 CROSS 28R, TAXI B W RWY 30");

        AssertCrossesWithoutHolding(run, ["28R"]);
    }

    [Fact]
    public void Solo_ARefusedCross_RefusesTheLine()
    {
        if (HoldingAt28ROnB(solo: true) is not { } run)
        {
            return;
        }

        int bar = HeldNode(run);
        CommandResult refused = run.Engine.SendCommand(Callsign, "CROSS 33, TAXI B W RWY 30");
        Output.WriteLine($"{refused.Message}");

        Assert.False(refused.Success);
        AssertStaysShortOf(run, bar);
    }

    /// <summary>Ticks until the aircraft has crossed each of <paramref name="runways"/>, failing when it holds short of one on the way.</summary>
    private void AssertCrossesWithoutHolding(Run run, string[] runways)
    {
        Phase? atStart = run.Aircraft.Phases?.CurrentPhase;
        var crossed = new HashSet<string>();
        TickUntil(
            run,
            () =>
            {
                Phase? phase = run.Aircraft.Phases?.CurrentPhase;
                if ((phase is HoldingShortPhase hold) && !ReferenceEquals(phase, atStart))
                {
                    Assert.DoesNotContain(runways, r => HoldShortAnnotator.TargetMatches(hold.HoldShort.TargetName, r));
                }

                if (phase is CrossingRunwayPhase crossing)
                {
                    crossed.UnionWith(runways.Where(r => HoldShortAnnotator.TargetMatches(crossing.RunwayId, r)));
                }

                return crossed.Count == runways.Length;
            }
        );
        Output.WriteLine($"crossed {string.Join(", ", crossed)}");
    }

    /// <summary>The pilot reads back each crossing of <paramref name="cleared"/> once.</summary>
    private void AssertReadsEachCrossingOnce(Run run, string[] cleared)
    {
        PilotTransmission readback = Assert.Single(run.Aircraft.PendingPilotTransmissions, static t => t.Kind == PilotTransmissionKind.Readback);
        string said = readback.Text;
        Output.WriteLine($"readback: {said}");
        foreach (string runway in cleared)
        {
            int times = Regex.Count(said, $"cross runways? [^,|]*{runway}");
            Assert.True(times == 1, $"crossing of {runway} read back {times} times: {said}");
        }
    }

    private Run? RollingToward28R(bool solo)
    {
        if (Parked(solo) is not { } run)
        {
            return null;
        }

        Send(run, ToTheBar);
        TickUntil(run, () => (run.Aircraft.Phases?.CurrentPhase is TaxiingPhase) && (run.Aircraft.GroundSpeed > 5));
        return run;
    }

    private static int HeldNode(Run run) => Assert.IsType<HoldingShortPhase>(run.Aircraft.Phases?.CurrentPhase).HoldShort.NodeId;

    private static List<HoldShortPoint> Crossings(TaxiRoute route, string runway) =>
        [.. route.HoldShortPoints.Where(h => (h.Reason == HoldShortReason.RunwayCrossing) && HoldShortAnnotator.TargetMatches(h.TargetName, runway))];

    private void AssertStaysShortOf(Run run, int bar)
    {
        for (int second = 0; second < StillHeldSeconds; second++)
        {
            run.Engine.TickOneSecond();
            Assert.False(run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase, $"crossing at t+{second}");
        }

        Assert.Equal(bar, TickToHoldShort(run).HoldShort.NodeId);
    }

    private Run? HoldingAt28ROnB(bool solo) => HoldingAt28ROnB(solo, ToTheBar);

    private Run? HoldingAt28ROnB(bool solo, string taxi)
    {
        if (Parked(solo) is not { } run)
        {
            return null;
        }

        Send(run, taxi);
        Assert.Contains(TickToHoldShort(run).HoldShort.NodeId, Bars(run, "28R", "B"));
        return run;
    }

    private Run? Parked(bool solo)
    {
        SimLogBuilder.CreateForTest(Output).InitializeSimLog();
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if ((TestVnasData.NavigationDb is null) || (groundData.GetLayout("OAK") is not { } layout))
        {
            return null;
        }

        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-new-taxi-drops-cross",
                ScenarioName = "New taxi drops cross",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                SoloTrainingMode = solo,
            },
        };
        AircraftState aircraft = KoakGroundSpawn.C700AtJsx1(engine, layout, Callsign);
        aircraft.AircraftType = Type;
        return new Run(engine, aircraft, layout);
    }
}
