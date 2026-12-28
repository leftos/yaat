using System.Text.Json;
using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>The service's tick contract, the engine's replay/playback guard, and the config's snapshot round trip.</summary>
public class ControllerAiServiceTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public ControllerAiServiceTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Tick_PublishesStaffing_TurnsRejectionsIntoAnomalies_AndTicksBrainsInRankOrder()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(AiTestFixture.ParkedAtOak, 7, MagneticDeclination.EvaluationDateUtc);
        SimScenarioState scenario = engine.Scenario!;
        scenario.ArtccConfig = _zoa;
        var order = new List<string>();
        var towerProbe = new ProbeBrain(tower, order);
        var groundProbe = new ProbeBrain(ground, order);
        var sink = new EngineAiCommandSink(engine);
        var config = new ControllerAiConfig
        {
            Seed = 3,
            EnabledPositionIds = [tower.PositionId, ground.PositionId],
            RoleOverrides = AiTestFixture.NoOverrides,
            RunwayInUse = null,
            RunwayConfigurations = AiTestFixture.NoRunwayConfigurations,
        };
        var service = new AiControllerService([towerProbe, groundProbe], new HeadlessAiStaffing([tower, ground], scenario), sink, config);
        scenario.ControllerAi = config;
        engine.ControllerAi = service;

        sink.Issue(new AiCommandRequest(1, tower, AiTestFixture.Callsign, "CTO", new AiIntent("probe", "")));
        AiTestFixture.Tick(engine, 1);

        Assert.Equal(["OAK_GND", "OAK_TWR"], order);
        // Published staffing is sorted by position id (the roster's order), not by role rank.
        Assert.Equal(
            new[] { tower.PositionId, ground.PositionId }.OrderBy(id => id, StringComparer.Ordinal),
            scenario.AiStaffedPositions.Select(p => p.PositionId)
        );
        Assert.True(scenario.PilotContacts.AnyAnswering);
        AiAnomalyEvent rejected = Assert.Single(scenario.AiAnomalies.Drain());
        Assert.Equal(AiAnomalyKind.CommandRejected, rejected.Kind);
        Assert.Equal(tower.PositionId, rejected.PositionId);
        Assert.StartsWith("CTO:", rejected.Detail, StringComparison.Ordinal);
        Assert.Equal(1, service.TickCount);
    }

    [Fact]
    public void TickControllerAi_IsAGuard_NotAScheduler()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(AiTestFixture.ParkedAtOak, 7, MagneticDeclination.EvaluationDateUtc);
        SimScenarioState scenario = engine.Scenario!;
        scenario.ArtccConfig = _zoa;
        var order = new List<string>();
        var config = new ControllerAiConfig
        {
            Seed = 3,
            EnabledPositionIds = [ground.PositionId],
            RoleOverrides = AiTestFixture.NoOverrides,
            RunwayInUse = null,
            RunwayConfigurations = AiTestFixture.NoRunwayConfigurations,
        };
        engine.ControllerAi = new AiControllerService(
            [new ProbeBrain(ground, order)],
            new HeadlessAiStaffing([ground], scenario),
            new EngineAiCommandSink(engine),
            config
        );

        // No config on the scenario: the AI is off.
        engine.TickControllerAi();
        Assert.Empty(order);

        scenario.ControllerAi = config;
        engine.TickControllerAi();
        Assert.Single(order);

        // A replay never runs the brains: their commands are already in the log.
        engine.RunProfile = RunProfile.Replay;
        engine.TickControllerAi();
        Assert.Single(order);
    }

    [Fact]
    public void SoloStudentOnAnAiPosition_SuspendsThatBrain()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(AiTestFixture.ParkedAtOak, 7, MagneticDeclination.EvaluationDateUtc);
        SimScenarioState scenario = engine.Scenario!;
        scenario.ArtccConfig = _zoa;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = tower.Identity;
        scenario.StudentPositionType = "TWR";
        var order = new List<string>();
        var config = new ControllerAiConfig
        {
            Seed = 3,
            EnabledPositionIds = [ground.PositionId, tower.PositionId],
            RoleOverrides = AiTestFixture.NoOverrides,
            RunwayInUse = null,
            RunwayConfigurations = AiTestFixture.NoRunwayConfigurations,
        };
        scenario.ControllerAi = config;
        engine.ControllerAi = new AiControllerService(
            [new ProbeBrain(ground, order), new ProbeBrain(tower, order)],
            new HeadlessAiStaffing([ground, tower], scenario),
            new EngineAiCommandSink(engine),
            config
        );

        engine.TickControllerAi();

        Assert.Equal(["OAK_GND"], order);
        Assert.Equal(["OAK_GND"], scenario.AiStaffedPositions.Select(p => p.Callsign));
    }

    [Fact]
    public void Config_RoundTripsThroughTheScenarioSnapshot_AndIsNullInPreFeatureSnapshots()
    {
        if (_zoa is null)
        {
            return;
        }

        string delivery = _zoa.FindPositionByCallsign("OAK_DEL", facilityHint: null)!.Id;
        string ground = _zoa.FindPositionByCallsign("OAK_GND", facilityHint: null)!.Id;
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(AiTestFixture.ParkedAtOak, 7, MagneticDeclination.EvaluationDateUtc);
        SimScenarioState scenario = engine.Scenario!;
        scenario.ControllerAi = new ControllerAiConfig
        {
            Seed = 99,
            EnabledPositionIds = [ground, delivery],
            RoleOverrides = new Dictionary<string, ControlRole>(StringComparer.Ordinal) { [delivery] = ControlRole.Ground },
            RunwayInUse = null,
            RunwayConfigurations = AiTestFixture.NoRunwayConfigurations,
        };
        scenario.AiAnomalies.Open(AiAnomalyKind.StuckAircraft, ground, "N1", 1, "");

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot(), RecordingJsonOptions.Default);
        StateSnapshotDto restored = JsonSerializer.Deserialize<StateSnapshotDto>(json, RecordingJsonOptions.Default)!;
        scenario.ControllerAi = null;
        engine.RestoreFromSnapshot(restored);

        Assert.NotNull(scenario.ControllerAi);
        Assert.Equal(99, scenario.ControllerAi.Seed);
        Assert.Equal([ground, delivery], scenario.ControllerAi.EnabledPositionIds);
        Assert.Equal(ControlRole.Ground, scenario.ControllerAi.RoleOverrides[delivery]);
        Assert.Equal(0, scenario.AiAnomalies.OpenCount);

        StateSnapshotDto preFeature = JsonSerializer.Deserialize<StateSnapshotDto>(
            json.Replace("\"ControllerAi\"", "\"ControllerAiRemoved\"", StringComparison.Ordinal),
            RecordingJsonOptions.Default
        )!;
        Assert.Null(preFeature.Scenario.ControllerAi);
    }

    [Fact]
    public void Tick_LaterBrainDecidesOnTheWorldBeforeAnEarlierBrainsCommand()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        uint? seenByTower = null;
        SimulationEngine engine = LoadScripted(
            _zoa,
            ground,
            context => Issue(context, ground, "SQ 4321"),
            tower,
            context => seenByTower = context.World.GetSnapshot().Single(a => a.Callsign == AiTestFixture.Callsign).Transponder.Code
        );
        uint before = engine.FindAircraft(AiTestFixture.Callsign)!.Transponder.Code;

        engine.TickControllerAi();

        Assert.NotEqual(4321u, before);
        Assert.Equal(before, seenByTower);
        Assert.Equal(4321u, engine.FindAircraft(AiTestFixture.Callsign)!.Transponder.Code);
    }

    [Fact]
    public void Tick_DispatchesInIssueOrder_AndOutcomesArriveOnTheNextTick()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        var outcomesByTick = new List<IReadOnlyList<AiCommandOutcome>>();
        SimulationEngine engine = LoadScripted(
            _zoa,
            ground,
            context =>
            {
                outcomesByTick.Add(context.Outcomes);
                if (outcomesByTick.Count == 1)
                {
                    Issue(context, ground, "SQ 4321");
                    Issue(context, ground, "CTO");
                }
            },
            tower,
            context =>
            {
                if (outcomesByTick.Count == 1)
                {
                    Issue(context, tower, "SQ 4322");
                }
            }
        );

        engine.TickControllerAi();
        engine.TickControllerAi();
        engine.TickControllerAi();

        Assert.Equal(3, outcomesByTick.Count);
        Assert.Empty(outcomesByTick[0]);
        Assert.Equal([("SQ 4321", true), ("CTO", false), ("SQ 4322", true)], outcomesByTick[1].Select(o => (o.Request.Canonical, o.Success)));
        Assert.Empty(outcomesByTick[2]);
        Assert.Equal(4322u, engine.FindAircraft(AiTestFixture.Callsign)!.Transponder.Code);
    }

    [Fact]
    public void Tick_BrainThrows_WhatWasIssuedBeforeIsStillDispatched()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        SimulationEngine engine = LoadScripted(
            _zoa,
            ground,
            context => Issue(context, ground, "SQ 4321"),
            tower,
            context =>
            {
                Issue(context, tower, "SQ 4322");
                throw new InvalidOperationException("probe");
            }
        );

        Assert.Throws<InvalidOperationException>(engine.TickControllerAi);

        Assert.Equal(["SQ 4321", "SQ 4322"], engine.ControllerAi!.Sink.DrainOutcomes().Select(o => o.Request.Canonical));
        Assert.Equal(4322u, engine.FindAircraft(AiTestFixture.Callsign)!.Transponder.Code);
    }

    private static SimulationEngine LoadScripted(
        ArtccConfigRoot zoa,
        AiPositionConfig ground,
        Action<AiTickContext> groundTick,
        AiPositionConfig tower,
        Action<AiTickContext> towerTick
    ) =>
        AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak,
            zoa,
            3,
            [ground, tower],
            null,
            position => new ScriptedBrain(position, position == ground ? groundTick : towerTick)
        );

    private static void Issue(AiTickContext context, AiPositionConfig from, string canonical) =>
        context.Sink.Issue(new AiCommandRequest(1, from, AiTestFixture.Callsign, canonical, new AiIntent("probe", "")));

    private sealed class ScriptedBrain(AiPositionConfig position, Action<AiTickContext> tick) : IPositionBrain
    {
        public AiPositionConfig Position => position;

        public void Tick(AiTickContext context) => tick(context);

        public void Reset() { }
    }

    private sealed class ProbeBrain(AiPositionConfig position, List<string> order) : IPositionBrain
    {
        public AiPositionConfig Position => position;

        public void Tick(AiTickContext context) => order.Add(position.Callsign);

        public void Reset() { }
    }
}
