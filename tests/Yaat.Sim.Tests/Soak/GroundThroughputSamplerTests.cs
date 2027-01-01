using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Soak;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Soak;

/// <summary>The ground throughput sampler and its report, on hand-placed aircraft and on the KOAK queue staging.</summary>
public class GroundThroughputSamplerTests
{
    private const int Seed = 42;
    private const int RunSeconds = 1800;

    public GroundThroughputSamplerTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private static void Sample(GroundThroughputSampler sampler, int from, int to, params AircraftState[] aircraft)
    {
        for (int t = from; t <= to; t++)
        {
            sampler.Sample(aircraft, t);
        }
    }

    /// <summary>A push away from any stand, as one stands partway through.</summary>
    private static PushbackPhase MidPush() => Push(startsAtStand: false);

    private static PushbackPhase Push(bool startsAtStand) =>
        new()
        {
            Move = TugMove.Straight(PushbackLegKind.Push, 100),
            PlannedEnd = GroundStagings.BesideBar,
            StartsAtStand = startsAtStand,
            ContinuesIntoNextMove = false,
            ContinuesStandPushOff = false,
        };

    private static LandingPhase TouchedDown()
    {
        RunwayInfo runway = GroundStagings.Oak28R().Runway;
        var dto = new LandingPhaseDto
        {
            Status = (int)PhaseStatus.Active,
            ElapsedSeconds = 20,
            FieldElevation = runway.ElevationFt,
            RunwayHeadingDeg = runway.TrueHeading.Degrees,
            ThresholdLat = runway.ThresholdLatitude,
            ThresholdLon = runway.ThresholdLongitude,
            TouchedDown = true,
            TouchdownGroundSpeedKts = 130,
            CanGoAround = false,
            LahsoHoldShortDistNm = 0,
            HasLahso = false,
            StoppedForLahso = false,
            CurrentStateValue = (int)LandingPhase.State.Rollout,
        };
        return LandingPhase.FromSnapshot(dto, null);
    }

    [Fact]
    public void ADeparture_IsCountedOnceAndNamedWhenItFirstHoldsAtItsBar()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState holding = GroundStagings.HoldingShort("UAL3", HoldShortReason.DestinationRunway);

        Sample(sampler, 1, 1, holding);
        Assert.Equal(["UAL3"], sampler.NewlyAtTheBar);
        Sample(sampler, 2, 7200, holding);

        Assert.Empty(sampler.NewlyAtTheBar);
        Assert.Equal(new ThroughputCount(1, 0.5), sampler.Build().Departures);
    }

    [Fact]
    public void AnArrival_IsCountedAtTouchdownAndAtTheGate()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState arrival = GroundStagings.OnGround("AAL1", GroundStagings.BesideBar, TouchedDown());

        Sample(sampler, 1, 10, arrival);
        GroundStagings.Enter(arrival, new AtParkingPhase());
        Sample(sampler, 11, 3600, arrival);

        GroundThroughputReport report = sampler.Build();
        Assert.Equal(new ThroughputCount(1, 1), report.Touchdowns);
        Assert.Equal(new ThroughputCount(1, 1), report.GateIns);
        Assert.Equal(0, report.StillAtGate);
    }

    /// <summary>The Parked auto-delete mode removes an arrival in the second it parks, before that second's sample.</summary>
    [Fact]
    public void AnArrivalRemovedAsItParks_IsCountedAtTheGate()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState arrival = GroundStagings.OnGround("AAL1", GroundStagings.BesideBar, TouchedDown());

        Sample(sampler, 1, 10, arrival);
        GroundStagings.Enter(arrival, new AtParkingPhase());
        Sample(sampler, 11, 3600);

        Assert.Equal(new ThroughputCount(1, 1), sampler.Build().GateIns);
    }

    [Fact]
    public void AnArrivalRemovedBeforeItParks_IsNotCountedAtTheGate()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState arrival = GroundStagings.OnGround("AAL1", GroundStagings.BesideBar, TouchedDown());

        Sample(sampler, 1, 10, arrival);
        Sample(sampler, 11, 3600);

        GroundThroughputReport report = sampler.Build();
        Assert.Equal(1, report.Touchdowns.Count);
        Assert.Equal(0, report.GateIns.Count);
    }

    [Fact]
    public void TheLongestStop_WinsOverAShorterLaterOne()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState taxier = GroundStagings.Taxier("AAL1", null);

        Sample(sampler, 1, 5, taxier);
        taxier.IndicatedAirspeed = 12;
        Sample(sampler, 6, 6, taxier);
        taxier.IndicatedAirspeed = 0;
        Sample(sampler, 7, 9, taxier);

        GroundThroughputReport report = sampler.Build();
        GroundStopRecord stop = Assert.Single(report.LongestStops);
        Assert.Equal((1.0, 5), (stop.StartSeconds, stop.LengthSeconds));
        Assert.Equal(5, report.LongestStopSeconds);
        Assert.Equal(5, report.MedianLongestStopSeconds);
        Assert.Equal(8, report.StoppedSecondsByCause[GroundStopCause.WaitingForController]);
    }

    [Fact]
    public void AStopsCause_IsTheOneWithTheMostSeconds()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState taxier = GroundStagings.Taxier("AAL1", null);
        taxier.Ground.Hold = HoldDirective.HoldPosition;

        Sample(sampler, 1, 2, taxier);
        taxier.Ground.Hold = null;
        Sample(sampler, 3, 6, taxier);

        GroundStopRecord stop = Assert.Single(sampler.Build().LongestStops);
        Assert.Equal(GroundStopCause.WaitingForController, stop.Cause);
        Assert.Equal(2, stop.SecondsByCause[GroundStopCause.OrderedHold]);
        Assert.Equal(4, stop.SecondsByCause[GroundStopCause.WaitingForController]);
    }

    [Fact]
    public void GateDelay_IsKeptApartForAiAndPresetDeparturesAndThoseStillThere()
    {
        var sampler = new GroundThroughputSampler(["SWA2"]);
        AircraftState ai = GroundStagings.OnGround("AAL1", GroundStagings.BesideBar, new AtParkingPhase());
        AircraftState preset = GroundStagings.OnGround("SWA2", GroundStagings.BesideBar, new AtParkingPhase());
        AircraftState stays = GroundStagings.OnGround("UAL3", GroundStagings.BesideBar, new AtParkingPhase());

        Sample(sampler, 1, 3, ai, preset, stays);
        GroundStagings.Enter(ai, new TaxiingPhase());
        Sample(sampler, 4, 9, ai, preset, stays);
        GroundStagings.Enter(preset, new TaxiingPhase());
        Sample(sampler, 10, 10, ai, preset, stays);

        GroundThroughputReport report = sampler.Build();
        Assert.Equal(new GateDelayStats(1, 3, 3), report.AiDrivenGateDelay);
        Assert.Equal(new GateDelayStats(1, 9, 9), report.PresetGateDelay);
        Assert.Equal(1, report.StillAtGate);
    }

    [Fact]
    public void ANormalPushOffAStand_AddsNoStoppedSecond()
    {
        ArtccConfigRoot? zoa = TestArtccConfig.LoadZoa();
        if (zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, Seed, []);
        var sampler = new GroundThroughputSampler([]);
        sampler.Sample(engine.World.GetSnapshot(), 0);
        CommandResult push = engine.SendCommand(AiTestFixture.Callsign, "PUSH");
        Assert.True(push.Success, push.Message);
        int pushSeconds = 0;
        for (int t = 1; t <= 600; t++)
        {
            AiTestFixture.Tick(engine, 1);
            AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
            if (aircraft.Phases?.CurrentPhase is not (PushbackPhase or TugReleasePhase))
            {
                break;
            }

            pushSeconds++;
            sampler.Sample(engine.World.GetSnapshot(), t);
        }

        Assert.True(pushSeconds > 0, "the push never started");
        Assert.Equal(0, sampler.Build().StoppedSecondsByCause.Values.Sum());
    }

    [Fact]
    public void APushWaitingOnAnAircraftOrHeld_IsStopped()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState waiting = GroundStagings.OnGround("AAL1", GroundStagings.BesideBar, MidPush());
        waiting.Ground.SetTowWaitsFor(["UAL3"]);
        AircraftState held = GroundStagings.OnGround("SWA2", GroundStagings.BesideBar, MidPush());
        held.Ground.Hold = HoldDirective.HoldPosition;

        Sample(sampler, 1, 4, waiting, held);

        Assert.Equal([4, 4], sampler.Build().LongestStops.Select(s => s.LengthSeconds));
    }

    [Fact]
    public void AnAircraftMissingFromASample_EndsItsStop()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState taxier = GroundStagings.Taxier("AAL1", null);

        Sample(sampler, 1, 5, taxier);
        Sample(sampler, 6, 6);
        Sample(sampler, 7, 9, taxier);

        Assert.Equal(5, sampler.Build().LongestStopSeconds);
    }

    [Fact]
    public void AnAircraftDeletedOnItsStand_IsNotStillAtTheGate()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState parked = GroundStagings.OnGround("AAL1", GroundStagings.BesideBar, new AtParkingPhase());

        Sample(sampler, 1, 3, parked);
        Sample(sampler, 4, 4);

        Assert.Equal(0, sampler.Build().StillAtGate);
    }

    [Fact]
    public void AStopAndGosPause_AddsNoStop()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState pausing = GroundStagings.OnGround("AAL1", GroundStagings.BesideBar, new StopAndGoPhase());

        Sample(sampler, 1, 5, pausing);

        Assert.Empty(sampler.Build().LongestStops);
    }

    /// <summary>A pushed aircraft with no way out, and a taxier that yields to it.</summary>
    private static (AircraftState Taxier, AircraftState Pushed) TaxierBehindAPush() =>
        (GroundStagings.Taxier("AAL1", "SWA2"), GroundStagings.OnGround("SWA2", GroundStagings.BesideBar, new HoldingAfterPushbackPhase()));

    [Fact]
    public void ARunEndingWithTwoStuckAircraft_ReportsBothFromTheNineHundredthSecond()
    {
        var sampler = new GroundThroughputSampler([]);
        (AircraftState taxier, AircraftState pushed) = TaxierBehindAPush();

        Sample(sampler, 1, 899, taxier, pushed);
        Assert.Empty(sampler.Build().StuckAtEnd);
        Sample(sampler, 900, 900, taxier, pushed);

        IReadOnlyList<StuckAircraftRecord> stuck = sampler.Build().StuckAtEnd;
        Assert.Equal([("AAL1", 900), ("SWA2", 900)], stuck.Select(s => (s.Callsign, s.StoppedSeconds)));
        Assert.Equal(["SWA2"], stuck[0].WaitsFor);
        Assert.Equal(taxier.Phases!.CurrentPhase!.Name, stuck[0].Phase);
        Assert.Equal(GroundStopCause.GroundConflict, stuck[0].Cause);
        Assert.Empty(stuck[1].WaitsFor);
        Assert.Equal(GroundStopCause.WaitingForController, stuck[1].Cause);
        Assert.All(stuck, s => Assert.Empty(s.CircleMembers));
    }

    [Fact]
    public void AWaitThroughTheAiGraph_ClosesTheCircle()
    {
        var blind = new GroundThroughputSampler([]);
        var sampler = new GroundThroughputSampler([]) { AiWaits = callsign => callsign == "SWA2" ? ["AAL1"] : [] };
        (AircraftState taxier, AircraftState pushed) = TaxierBehindAPush();

        Sample(blind, 1, 900, taxier, pushed);
        Sample(sampler, 1, 900, taxier, pushed);

        Assert.Empty(blind.Build().Circles);
        GroundThroughputReport report = sampler.Build();
        WaitCircle circle = Assert.Single(report.Circles);
        Assert.Equal(["AAL1", "SWA2"], circle.Members);
        Assert.Equal(WaitCircleKind.Alley, circle.Kind);
        Assert.All(report.StuckAtEnd, s => Assert.Equal(["AAL1", "SWA2"], s.CircleMembers));
        string text = GroundThroughputReportText.Format(report, "circle");
        Assert.Contains("alley  AAL1 -> SWA2 -> AAL1\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ACircleOfTaxiers_IsNoAlleyCircle()
    {
        var sampler = new GroundThroughputSampler([]);

        Sample(sampler, 1, 120, GroundStagings.Taxier("UAL3", "AAL1"), GroundStagings.Taxier("SWA2", "UAL3"), GroundStagings.Taxier("AAL1", "SWA2"));

        WaitCircle circle = Assert.Single(sampler.Build().Circles);
        Assert.Equal(["AAL1", "SWA2", "UAL3"], circle.Members);
        Assert.Equal(WaitCircleKind.Other, circle.Kind);
    }

    [Fact]
    public void APushOnItsStandWaitingForTheTaxierThatYieldsToIt_IsAStandCircleUntilItLeavesTheStand()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState taxier = GroundStagings.Taxier("QXE2225", "SWA924");
        AircraftState pushing = GroundStagings.OnGround("SWA924", GroundStagings.BesideBar, Push(startsAtStand: true));
        pushing.Ground.SetTowWaitsFor(["QXE2225"]);

        Sample(sampler, 1, 119, taxier, pushing);
        Assert.Empty(sampler.Build().Circles);

        Sample(sampler, 120, 900, taxier, pushing);
        GroundThroughputReport report = sampler.Build();
        WaitCircle circle = Assert.Single(report.Circles);
        Assert.Equal(["QXE2225", "SWA924"], circle.Members);
        Assert.Equal(WaitCircleKind.Stand, circle.Kind);
        Assert.Equal("QXE2225", Assert.Single(report.StuckAtEnd).Callsign);
        Assert.Equal("QXE2225", Assert.Single(report.LongestStops).Callsign);
        Assert.Equal(1, report.StillAtGate);
        Assert.Contains("stand  QXE2225 -> SWA924 -> QXE2225\n", GroundThroughputReportText.Format(report, "stand"), StringComparison.Ordinal);

        GroundStagings.Enter(pushing, MidPush());
        Sample(sampler, 901, 901, taxier, pushing);
        Assert.Empty(sampler.Build().Circles);
    }

    [Fact]
    public void TwoAircraftEachToldBehindTheOther_AreOneCircle()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState first = GroundStagings.Taxier("AAL1", null);
        AircraftState second = GroundStagings.Taxier("SWA2", null);
        first.DeferredDispatches.Add(new DeferredDispatch(new CompoundCommand([]), "SWA2"));
        second.DeferredDispatches.Add(new DeferredDispatch(new CompoundCommand([]), "AAL1"));

        Sample(sampler, 1, 120, first, second);

        Assert.Equal(["AAL1", "SWA2"], Assert.Single(sampler.Build().Circles).Members);
    }

    [Fact]
    public void AGiveWayStillInItsReactionDelay_ClosesTheCircle()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState first = GroundStagings.Taxier("AAL1", "SWA2");
        AircraftState second = GroundStagings.Taxier("SWA2", null);
        CompoundCommand taxi = CommandParser.ParseCompound("TAXI W GIVEWAY AAL1").Value!;
        second.DeferredDispatches.Add(new DeferredDispatch(5.0, taxi) { IsReactionDelay = true });

        Sample(sampler, 1, 120, first, second);

        Assert.Equal(["AAL1", "SWA2"], Assert.Single(sampler.Build().Circles).Members);
    }

    [Fact]
    public void AChain_IsNoCircle()
    {
        var sampler = new GroundThroughputSampler([]);

        Sample(sampler, 1, 900, GroundStagings.Taxier("AAL1", "SWA2"), GroundStagings.Taxier("SWA2", "UAL3"), GroundStagings.Taxier("UAL3", null));

        GroundThroughputReport report = sampler.Build();
        Assert.Equal(3, report.StuckAtEnd.Count);
        Assert.Empty(report.Circles);
    }

    [Fact]
    public void AnAircraftThatLeft_IsNotStuck()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState stays = GroundStagings.Taxier("AAL1", "SWA2");
        AircraftState leaves = GroundStagings.Taxier("SWA2", "AAL1");

        Sample(sampler, 1, 1000, stays, leaves);
        Sample(sampler, 1001, 1001, stays);

        GroundThroughputReport report = sampler.Build();
        Assert.Equal("AAL1", Assert.Single(report.StuckAtEnd).Callsign);
        Assert.Empty(report.Circles);
    }

    [Fact]
    public void AStopUnder120Seconds_MakesNoCircle()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState first = GroundStagings.Taxier("AAL1", "SWA2");
        AircraftState second = GroundStagings.Taxier("SWA2", "AAL1");

        Sample(sampler, 1, 1, first);
        Sample(sampler, 2, 120, first, second);
        Assert.Empty(sampler.Build().Circles);

        Sample(sampler, 121, 121, first, second);
        Assert.Single(sampler.Build().Circles);
    }

    [Fact]
    public void AHoldAtAnExplicitBar_IsTimedUntilItIsCleared()
    {
        var sampler = new GroundThroughputSampler([]);
        AircraftState holding = GroundStagings.HoldingShort("AAL1", HoldShortReason.ExplicitHoldShort, "B");
        AircraftState departure = GroundStagings.HoldingShort("UAL3", HoldShortReason.DestinationRunway);

        Sample(sampler, 1, 5, holding, departure);
        ((HoldingShortPhase)holding.Phases!.CurrentPhase!).HoldShort.IsCleared = true;
        Sample(sampler, 6, 9, holding, departure);

        GroundThroughputReport report = sampler.Build();
        Assert.Equal([new BarHoldRecord("AAL1", "B", 1, 5)], report.BarHolds);
        Assert.Contains(
            "\nHOLDS AT AN EXPLICIT BAR  1, longest 5 s\ncallsign      start@s  length  target\nAAL1                1       5  B\n",
            GroundThroughputReportText.Format(report, "bar"),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void NoSamples_GiveZeroRates()
    {
        GroundThroughputReport report = new GroundThroughputSampler([]).Build();

        Assert.Equal(new ThroughputCount(0, 0), report.Departures);
        Assert.Equal(new ThroughputCount(0, 0), report.Touchdowns);
        Assert.Equal(new ThroughputCount(0, 0), report.GateIns);
        Assert.Equal(0, report.MedianLongestStopSeconds);
        Assert.All(Enum.GetValues<GroundStopCause>(), c => Assert.Equal(0, report.StoppedSecondsByCause[c]));
        string text = GroundThroughputReportText.Format(report, "empty");
        Assert.DoesNotContain("NaN", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Infinity", text, StringComparison.Ordinal);
    }

    [Fact]
    public void TheKoakQueue_SampledEverySecond_GivesTheSameTextForTheSameSeed()
    {
        ArtccConfigRoot? zoa = TestArtccConfig.LoadZoa();
        string path = Path.Combine(TickRecorder.FindRepoRoot(), "docs", "atctrainer-scenario-examples", "01H08FSWF5NCDXTQMQ3BWB0BND.json");
        if (zoa is null || !File.Exists(path))
        {
            return;
        }

        (GroundThroughputReport report, string first) = RunQueue(zoa, path);
        (_, string second) = RunQueue(zoa, path);

        Assert.True(report.Departures.Count > 0, first);
        Assert.True(report.StoppedSecondsByCause.Values.Sum() > 0, first);
        Assert.Equal(first, second);
    }

    private static (GroundThroughputReport Report, string Text) RunQueue(ArtccConfigRoot zoa, string path)
    {
        JsonObject root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        root.Remove("aircraftGenerators");
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.LoadWith(root.ToJsonString(), zoa, Seed, [ground], "30", p => new GroundBrain(p));
        var sampler = new GroundThroughputSampler([]);
        for (int t = 1; t <= RunSeconds; t++)
        {
            AiTestFixture.Tick(engine, 1);
            sampler.Sample(engine.World.GetSnapshot(), t);
        }

        GroundThroughputReport report = sampler.Build();
        return (report, GroundThroughputReportText.Format(report, "KOAK queue"));
    }
}
