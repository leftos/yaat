using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The "holding short, ready" call of a pilot that stands at its departure bar while still on AI Ground's frequency: withheld until
/// Ground sends it to the tower, and made anyway when Ground does not.
/// </summary>
public class ReadyCallOnGroundTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public ReadyCallOnGroundTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void OnAiGroundsFrequency_TheCallWaitsForTheTransfer_AndGoesToTheTower()
    {
        AiPositionConfig ground = TestAiPositions.OakGround(Zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(Zoa);
        AircraftState aircraft = AtOak(ground);
        PhaseContext ctx = Context(aircraft, ground, tower);
        HoldingShortPhase phase = AtTheDepartureBar();

        phase.OnStart(ctx);
        TickAt(phase, ctx, 30);
        AssertSilentOn(aircraft, ground);

        aircraft.TuneByAiTransfer(tower.Identity);
        TickAt(phase, ctx, 31);
        TickAt(phase, ctx, 32);

        AssertCalledTheTower(aircraft, tower);
    }

    [Fact]
    public void NoTransferForAMinute_TheCallIsMadeAnyway_Once()
    {
        AiPositionConfig ground = TestAiPositions.OakGround(Zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(Zoa);
        AircraftState aircraft = AtOak(ground);
        PhaseContext ctx = Context(aircraft, ground, tower);
        HoldingShortPhase phase = AtTheDepartureBar();

        phase.OnStart(ctx);
        TickAt(phase, ctx, HoldingShortPhase.ReadyCallOnGroundWaitSeconds - 0.25);
        AssertSilentOn(aircraft, ground);

        TickAt(phase, ctx, HoldingShortPhase.ReadyCallOnGroundWaitSeconds);
        TickAt(phase, ctx, HoldingShortPhase.ReadyCallOnGroundWaitSeconds + 1);

        AssertCalledTheTower(aircraft, tower);
    }

    [Theory]
    [InlineData("tuned to nothing")]
    [InlineData("no AI Ground")]
    [InlineData("the Ground of another airport")]
    public void NotOnTheAirportsAiGround_TheCallIsMadeOnArrival(string why)
    {
        AiPositionConfig ground = (why == "the Ground of another airport") ? TestAiPositions.SfoGround(Zoa) : TestAiPositions.OakGround(Zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(Zoa);
        AircraftState aircraft = AtOak(ground);
        if (why == "tuned to nothing")
        {
            aircraft.TunedPosition = null;
        }

        AtTheDepartureBar().OnStart((why == "no AI Ground") ? Context(aircraft, tower) : Context(aircraft, ground, tower));

        AssertCalledTheTower(aircraft, tower);
    }

    [Fact]
    public void RestoredWhileTheCallWaits_ItStillWaits_ThenIsMade()
    {
        AiPositionConfig ground = TestAiPositions.OakGround(Zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(Zoa);
        AircraftState aircraft = AtOak(ground);
        PhaseContext ctx = Context(aircraft, ground, tower);
        HoldingShortPhase before = AtTheDepartureBar();
        before.OnStart(ctx);
        TickAt(before, ctx, 20);

        var phase = HoldingShortPhase.FromSnapshot((HoldingShortPhaseDto)before.ToSnapshot());

        Assert.Equal(20, phase.ElapsedSeconds);
        phase.OnTick(ctx);
        AssertSilentOn(aircraft, ground);

        aircraft.TuneByAiTransfer(tower.Identity);
        phase.OnTick(ctx);
        AssertCalledTheTower(aircraft, tower);
    }

    /// <summary>A solo student on approach that works down to the tower: nobody holds a tower position, so Ground sends nobody.</summary>
    [Fact]
    public void GroundWithNoTowerToSendTo_TheCallIsMadeOnArrival_AndNothingIsSent()
    {
        SimulationEngine engine = SoloAtOak("NCT_APP");

        (double atBar, double ready) = RunToTheReadyCall(engine, AiTestFixture.Tick);

        Assert.Equal(atBar, ready);
        AiTestFixture.Tick(engine, 30);
        Assert.DoesNotContain(
            engine.Scenario!.ActionLog.OfType<RecordedCommand>(),
            said => said.Command.StartsWith("CT OAK_TWR", StringComparison.Ordinal)
        );
    }

    [Theory]
    [InlineData("NCT_APP", 0)]
    [InlineData("OAK_TWR", HoldingShortPhase.ReadyCallOnGroundWaitSeconds)]
    public void Replay_MakesTheCallInTheLiveRunsSecond(string student, double waitSeconds)
    {
        Assert.SkipWhen(!File.Exists(ZoaSnapshotPath), "ZOA config not available");
        SimulationEngine live = SoloAtOak(student);
        SimScenarioState scenario = live.Scenario!;
        (double atBar, double ready) = RunToTheReadyCall(live, AiTestFixture.Tick);
        Assert.InRange(ready - atBar, waitSeconds, waitSeconds + 1);

        var replay = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        replay.Replay(
            new SessionRecording
            {
                Version = 2,
                ScenarioJson = AtStand29,
                RngSeed = 7,
                SessionStartUtc = scenario.SessionStartUtc,
                ArtccConfigJson = File.ReadAllText(ZoaSnapshotPath),
                ToweredAirportIds = scenario.ToweredAirports.Ids,
                StudentPositionState = new ReplayStudentPosition(scenario.StudentPosition, null, scenario.StudentPositionType, false),
                Actions =
                [
                    new RecordedSettingChange(0, "SoloTrainingMode", "true"),
                    new RecordedSettingChange(0, "StudentLowestWorkedLevel", "TWR"),
                    .. scenario.ActionLog,
                ],
                TotalElapsedSeconds = scenario.ElapsedSeconds,
                InitialControllerAi = scenario.ControllerAi!.ToSnapshot(),
            },
            0
        );

        Assert.Equal((atBar, ready), RunToTheReadyCall(replay, (engine, _) => engine.ReplayOneSecond()));
    }

    [Fact]
    public void RestoredAtTheBarDuringTheWait_TheCallIsMadeInTheLiveRunsSecond()
    {
        SimulationEngine live = SoloAtOak("OAK_TWR");
        AiTestFixture.TickUntil(live, AiTestFixture.Callsign, TaxiRouteProgressTests.IsAtTheDepartureBar, 600);
        AiTestFixture.Tick(live, 20);
        Assert.Null(live.FindAircraft(AiTestFixture.Callsign)!.PendingPilotRequest);

        SimulationEngine restored = AiTestFixture.Load(AtStand29, Zoa, 7, [TestAiPositions.OakGround(Zoa)]);
        restored.RestoreFromSnapshot(live.CaptureSnapshot());

        double liveReady = RunToTheReadyCall(live, AiTestFixture.Tick).Ready;
        Assert.Equal(liveReady, RunToTheReadyCall(restored, AiTestFixture.Tick).Ready);
    }

    /// <summary>What a replay and a restore publish, with no brain run: a person signed on to the tower works it.</summary>
    [Fact]
    public void PublishedTower_IsAPersons_WhileOneAttendsIt()
    {
        AiPositionConfig ground = TestAiPositions.OakGround(Zoa);
        SimulationEngine engine = AiTestFixture.Load(AtStand29, Zoa, 7, [ground]);
        engine.PublishAiStaffing();
        Assert.Null(engine.Scenario!.TowersForGround.At("OAK"));

        engine.Attendance.Replace([TestAiPositions.FromCatalog(Zoa, "OAK", "OAK_TWR").PositionId], Zoa);
        engine.PublishAiStaffing();

        Assert.Equal(
            new TowerForGround(Assert.Single(ground.AirportIds), "OAK_TWR", IsPlayedByAi: false),
            engine.Scenario.TowersForGround.At("KOAK")
        );
    }

    private const string ZoaSnapshotPath = "TestData/artcc-zoa-snapshot.json";

    private static readonly string AtStand29 = AiTestFixture.ParkedAtOak.Replace("\"SIG1\"", "\"29\"", StringComparison.Ordinal);

    /// <summary>
    /// The C172 taxiing from stand 29 to runway 30 on OAK Ground's frequency, that position alone AI-staffed, with a solo student that
    /// works down to the tower. Ground sends nobody of itself where the student is the tower, so there the wait runs out.
    /// </summary>
    private SimulationEngine SoloAtOak(string student)
    {
        AiPositionConfig position = (student == "OAK_TWR") ? TestAiPositions.OakTower(Zoa) : TestAiPositions.NorCalApproach(Zoa);
        SimulationEngine engine = AiTestFixture.LoadWith(
            AtStand29,
            Zoa,
            7,
            [TestAiPositions.OakGround(Zoa)],
            null,
            ground => (student == "OAK_TWR") ? new ObserverBrain(ground) : new GroundBrain(ground)
        );
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = position.Identity;
        scenario.StudentPositionType = position.PositionType;
        scenario.StudentLowestWorkedLevel = AtcPositionLevel.Tower;
        foreach (string command in new[] { "CT OAK_GND", "TAXIAUTO 30" })
        {
            CommandResult given = engine.SendCommand(AiTestFixture.Callsign, command);
            Assert.True(given.Success, $"{command}: {given.Message}");
        }

        return engine;
    }

    /// <summary>The seconds at which the C172 stood at its departure bar and at which it had called ready there.</summary>
    private static (double AtBar, double Ready) RunToTheReadyCall(SimulationEngine engine, Action<SimulationEngine, int> tick)
    {
        double? atBar = null;
        for (int t = 0; t < 900; t++)
        {
            AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
            double now = engine.Scenario!.ElapsedSeconds;
            atBar ??= TaxiRouteProgressTests.IsAtTheDepartureBar(aircraft) ? now : null;
            if ((atBar is { } since) && (aircraft.PendingPilotRequest is { Kind: PilotPendingRequestKind.Takeoff }))
            {
                return (since, now);
            }

            tick(engine, 1);
        }

        throw new InvalidOperationException($"no ready call; at the bar since {atBar}");
    }

    private ArtccConfigRoot Zoa
    {
        get
        {
            Assert.SkipWhen(_zoa is null, "ZOA config not available");
            return _zoa!;
        }
    }

    private static void AssertSilentOn(AircraftState aircraft, AiPositionConfig ground)
    {
        Assert.Empty(aircraft.PendingPilotTransmissions);
        Assert.Null(aircraft.PendingPilotRequest);
        Assert.Equal(ground.Identity, aircraft.TunedPosition);
    }

    private static void AssertCalledTheTower(AircraftState aircraft, AiPositionConfig tower)
    {
        Assert.Single(aircraft.PendingPilotTransmissions);
        Assert.Equal(PilotPendingRequestKind.Takeoff, aircraft.PendingPilotRequest?.Kind);
        Assert.Equal(tower.Identity, aircraft.TunedPosition);
        Assert.Contains(tower.PositionId, aircraft.AiInitialContactPositionIds);
    }

    private static AircraftState AtOak(AiPositionConfig tunedTo) =>
        new()
        {
            Callsign = "N152SP",
            AircraftType = "C172",
            Position = new LatLon(37.72, -122.22),
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
            TunedPosition = tunedTo.Identity,
        };

    private PhaseContext Context(AircraftState aircraft, params AiPositionConfig[] staffed) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategory.Piston,
            DeltaSeconds = 1.0,
            FieldElevation = 0,
            Logger = NullLogger.Instance,
            PilotContacts = PilotContactRoster.Build(false, null, null, null, staffed, Zoa),
        };

    private static HoldingShortPhase AtTheDepartureBar() =>
        new(
            new HoldShortPoint
            {
                NodeId = 1,
                Reason = HoldShortReason.DestinationRunway,
                TargetName = "28R",
            },
            HoldShortArrival.HeldShort
        );

    private static void TickAt(HoldingShortPhase phase, PhaseContext ctx, double elapsedSeconds)
    {
        phase.ElapsedSeconds = elapsedSeconds;
        phase.OnTick(ctx);
    }
}
