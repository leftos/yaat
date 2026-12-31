using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Auto-cross clears every crossing it covers, the re-crossing of the runway just landed on included, whether the TAXI is given on
/// the landing rollout or after the exit.
/// </summary>
public sealed class AutoCrossClearsEveryCrossingTests(ITestOutputHelper output) : ExitAtGArrivalTests(output)
{
    private const string OakTaxi = "TAXI C B W W1 30";

    [Theory]
    [InlineData(true, AutoCrossRunwayMode.All, "", "", true)]
    [InlineData(false, AutoCrossRunwayMode.All, "", "", true)]
    [InlineData(true, AutoCrossRunwayMode.InactiveOnly, "28R", "", false)]
    [InlineData(false, AutoCrossRunwayMode.InactiveOnly, "28R", "", false)]
    [InlineData(true, AutoCrossRunwayMode.InactiveOnly, "30", "", true)]
    [InlineData(false, AutoCrossRunwayMode.InactiveOnly, "30", "", true)]
    [InlineData(true, AutoCrossRunwayMode.Off, "", "", false)]
    [InlineData(false, AutoCrossRunwayMode.Off, "", "", false)]
    [InlineData(true, AutoCrossRunwayMode.All, "", " HS 28R", false)]
    [InlineData(false, AutoCrossRunwayMode.All, "", " HS 28R", false)]
    public void Oak_TaxiBackOverTheLandingRunway_FollowsTheMode(
        bool onRollout,
        AutoCrossRunwayMode mode,
        string active,
        string holdShort,
        bool crosses
    ) => AssertMode(new Arrival("OAK", "28R", "B738", OakTaxi + holdShort), onRollout, mode, active, crosses);

    [Theory]
    [InlineData(AutoCrossRunwayMode.All, "", true)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly, "28L", false)]
    [InlineData(AutoCrossRunwayMode.Off, "", false)]
    public void Sfo_TaxiBackOverTheLandingRunway_AfterTheExit_FollowsTheMode(AutoCrossRunwayMode mode, string active, bool crosses) =>
        AssertMode(new Arrival("SFO", "28L", "A320", "TAXIAUTO @B2"), false, mode, active, crosses);

    [Theory]
    [InlineData(AutoCrossRunwayMode.All)]
    [InlineData(AutoCrossRunwayMode.InactiveOnly)]
    public void HoldingAtACrossingBar_WhenAutoCrossIsTurnedOn_Goes(AutoCrossRunwayMode mode)
    {
        if (ArriveAs("B738", Exited) is not { } run)
        {
            return;
        }

        Send(run, OakTaxi);
        HoldingShortPhase hold = TickToHoldShort(run);
        Assert.Equal(HoldShortReason.RunwayCrossing, hold.HoldShort.Reason);

        run.Engine.Scenario!.AutoCrossRunwayMode = mode;
        run.Engine.World.ApplyAutoCrossToActiveTaxiRoutes(mode, run.Engine.Scenario.ActiveRunways);

        TickUntil(run, () => run.Aircraft.Phases?.CurrentPhase is CrossingRunwayPhase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PulledUpToAParallel_WaitsForATaxi(bool restored)
    {
        if (PulledUpTo28R() is not { } run)
        {
            return;
        }

        if (restored)
        {
            run.Engine.RestoreFromSnapshot(run.Engine.CaptureSnapshot());
            run = run with { Aircraft = run.Engine.World.GetSnapshot().First(a => a.Callsign == Callsign) };
        }

        TurnOnAutoCross(run);
        Tick(run, 30);
        Assert.IsType<HoldingShortPhase>(run.Aircraft.Phases?.CurrentPhase);

        Send(run, "TAXI G C");
        double nearestFt = double.MaxValue;
        TickUntil(
            run,
            () =>
            {
                string? heldAt = (run.Aircraft.Phases?.CurrentPhase as HoldingShortPhase)?.HoldShort.TargetName;
                Assert.False(HoldShortAnnotator.TargetMatches(heldAt, "28R"), "held short of 28R after the TAXI");
                nearestFt = Math.Min(nearestFt, CentrelineFt(run, "28R", run.Aircraft.Position));
                return heldAt == "C";
            }
        );
        Assert.True(nearestFt < OnTheRunwayFt, $"never went over 28R: {nearestFt:F0} ft from its centreline at the nearest");
    }

    /// <summary>How near (ft) 28R's centreline a tick of the crossing passes, at one position a second.</summary>
    private const double OnTheRunwayFt = 60.0;

    [Theory]
    [InlineData("RES")]
    [InlineData("CROSS")]
    [InlineData("CROSS 28R")]
    [InlineData("HS 28R")]
    public void PulledUpToAParallel_OtherCommandsAnswerAsWithoutAutoCross(string command)
    {
        if ((PulledUpTo28R() is not { } plain) || (PulledUpTo28R() is not { } auto))
        {
            return;
        }

        TurnOnAutoCross(auto);
        CommandResult expected = plain.Engine.SendCommand(Callsign, command);
        CommandResult actual = auto.Engine.SendCommand(Callsign, command);
        Output.WriteLine($"{command}: {expected.Success} {expected.Message} / {actual.Success} {actual.Message}");

        Assert.Equal((expected.Success, expected.Message), (actual.Success, actual.Message));
        Tick(plain, 30);
        Tick(auto, 30);
        Assert.Equal(plain.Aircraft.Phases?.CurrentPhase?.Name, auto.Aircraft.Phases?.CurrentPhase?.Name);
    }

    private static void TurnOnAutoCross(Run run)
    {
        run.Engine.Scenario!.AutoCrossRunwayMode = AutoCrossRunwayMode.All;
        run.Engine.World.ApplyAutoCrossToActiveTaxiRoutes(AutoCrossRunwayMode.All, run.Engine.Scenario.ActiveRunways);
    }

    /// <summary>A C172 landed on 28L that left it at G and pulled up to 28R's bar.</summary>
    private Run? PulledUpTo28R()
    {
        SimLogBuilder.CreateForTest(Output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand("OAK", "28L", Type, Callsign, 1.0) is not { } spawned)
        {
            return null;
        }

        var run = new Run(spawned.Engine, spawned.Aircraft, spawned.Aircraft.Ground.Layout!);
        run.Engine.Scenario!.AutoPullUpToParallel = true;
        run.Engine.Scenario.SoloTrainingMode = true;
        Send(run, "EXIT G");
        Assert.True(HoldShortAnnotator.TargetMatches(TickToHoldShort(run).HoldShort.TargetName, "28R"));
        return run;
    }

    [Fact]
    public void SnapshotWithTheRemovedRecrossingMember_Loads()
    {
        var dto = new HoldShortPointDto
        {
            NodeId = 7,
            RunwayId = "28R",
            IsSatisfied = false,
        };
        JsonObject json = JsonSerializer.SerializeToNode(dto, RecordingJsonOptions.Default)!.AsObject();
        json["RecrossesLandingRunway"] = true;

        HoldShortPointDto? loaded = json.Deserialize<HoldShortPointDto>(RecordingJsonOptions.Default);

        Assert.Equal(7, loaded?.NodeId);
    }

    private sealed record Arrival(string Airport, string Runway, string Type, string Taxi);

    private void AssertMode(Arrival arrival, bool onRollout, AutoCrossRunwayMode mode, string active, bool crosses)
    {
        SimLogBuilder.CreateForTest(Output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand(arrival.Airport, arrival.Runway, arrival.Type, Callsign, 1.0) is not { } spawned)
        {
            return;
        }

        var run = new Run(spawned.Engine, spawned.Aircraft, spawned.Aircraft.Ground.Layout!);
        SimScenarioState scenario = run.Engine.Scenario!;
        scenario.AutoCrossRunwayMode = mode;
        scenario.ActiveRunways = ActiveRunways.Empty.With(
            arrival.Airport,
            [.. active.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(r => new ActiveRunway(r, ActiveRunwayUse.Both))]
        );
        if (arrival.Airport == "SFO")
        {
            Send(run, "ER D");
        }

        TickUntil(run, () => onRollout ? run.Aircraft.Phases?.CurrentPhase is LandingPhase { } && (run.Aircraft.GroundSpeed < 100) : Exited(run));
        Send(run, arrival.Taxi);
        TaxiRoute route = Assert.IsType<TaxiRoute>(run.Aircraft.ActiveOrStoredTaxiRoute);
        Output.WriteLine(string.Join(", ", route.HoldShortPoints.Select(h => $"{h.TargetName}@{h.NodeId} {h.Reason} cleared={h.IsCleared}")));

        TickUntil(run, () => CrossingOthersUntil(run, arrival.Runway) is not null);

        Assert.Equal(crosses, CrossingOthersUntil(run, arrival.Runway));
    }

    /// <summary><see cref="Meets"/>, giving a CROSS at each hold short of another runway on the way there.</summary>
    private bool? CrossingOthersUntil(Run run, string runway)
    {
        if (
            run.Aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort: { Reason: HoldShortReason.RunwayCrossing, TargetName: { } other } }
            && !HoldShortAnnotator.TargetMatches(other, runway)
        )
        {
            Send(run, $"CROSS {other.Split('/')[0]}");
            run.Engine.TickOneSecond();
        }

        return Meets(run, runway);
    }

    /// <summary>True once crossing <paramref name="runway"/>, false once holding short of it, null before either.</summary>
    private static bool? Meets(Run run, string runway) =>
        run.Aircraft.Phases?.CurrentPhase switch
        {
            CrossingRunwayPhase crossing when HoldShortAnnotator.TargetMatches(crossing.RunwayId, runway) => true,
            HoldingShortPhase hold when HoldShortAnnotator.TargetMatches(hold.HoldShort.TargetName, runway) => false,
            _ => null,
        };
}
