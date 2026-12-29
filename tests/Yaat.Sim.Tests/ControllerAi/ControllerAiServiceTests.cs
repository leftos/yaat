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

        sink.Issue(new AiCommandRequest(1, tower, AiTestFixture.Callsign, "CTO", new AiIntent("probe", ""), null));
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
    public void RecordedSetting_SetsTheConfig_AndAnEmptyValueClearsIt()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(AiTestFixture.ParkedAtOak, 7, MagneticDeclination.EvaluationDateUtc);
        SimScenarioState scenario = engine.Scenario!;
        var config = new ControllerAiConfig
        {
            Seed = 99,
            EnabledPositionIds = ["ground-id", "delivery-id"],
            RoleOverrides = new Dictionary<string, ControlRole>(StringComparer.Ordinal) { ["delivery-id"] = ControlRole.Ground },
            RunwayInUse = "28R",
            RunwayConfigurations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["KSFO"] = "SFOE" },
        };
        string json = JsonSerializer.Serialize(config.ToSnapshot());

        engine.ApplySettingChange(new RecordedSettingChange(0, "ControllerAi", json));

        Assert.NotNull(scenario.ControllerAi);
        Assert.Equal(json, JsonSerializer.Serialize(scenario.ControllerAi.ToSnapshot()));

        engine.ApplySettingChange(new RecordedSettingChange(5, "ControllerAi", "{ not json"));
        Assert.Equal(99, scenario.ControllerAi?.Seed);

        engine.ApplySettingChange(new RecordedSettingChange(6, "ControllerAi", null));
        Assert.Null(scenario.ControllerAi);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    public void RecordedSettingTurnedOff_ClearsThePublishedPositionsAtOnce(string? value)
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, [TestAiPositions.OakGround(_zoa!)]);
        SimScenarioState scenario = engine.Scenario!;
        AiTestFixture.Tick(engine, 1);
        Assert.Single(scenario.AiStaffedPositions);

        engine.ApplySettingChange(new RecordedSettingChange(1, "ControllerAi", value));

        Assert.Null(scenario.ControllerAi);
        Assert.Empty(scenario.AiStaffedPositions);
    }

    [Fact]
    public void PersonLeavesAPosition_ItsBrainAloneIsReset_AndWhatArrivedMeanwhileIsNotCountedAsRefused()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa!);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground, tower]);
        SimScenarioState scenario = engine.Scenario!;
        var groundBrain = new ResetCountingBrain(ground);
        var towerBrain = new ResetCountingBrain(tower);
        var staffing = new SwitchedStaffing([ground, tower]);
        var sink = new EngineAiCommandSink(engine);
        engine.ControllerAi = new AiControllerService([groundBrain, towerBrain], staffing, sink, scenario.ControllerAi!);
        AiTestFixture.Tick(engine, 1);
        long before = engine.ControllerAi.Numbers.Next();

        staffing.Held = ground.PositionId;
        sink.Issue(new AiCommandRequest(before, ground, AiTestFixture.Callsign, "CTO", new AiIntent("probe", ""), null));
        AiTestFixture.Tick(engine, 2);
        Assert.Equal(0, groundBrain.Resets);

        staffing.Held = null;
        AiTestFixture.Tick(engine, 2);

        Assert.Equal(1, groundBrain.Resets);
        Assert.Equal(0, towerBrain.Resets);
        Assert.Equal(before + 1, engine.ControllerAi.Numbers.Next());
        Assert.DoesNotContain(scenario.AiAnomalies.Drain(), a => a.Kind == AiAnomalyKind.CommandRejected);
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
    public void Tick_BrainThrows_NothingOfThatTickIsDispatched()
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
        uint before = engine.FindAircraft(AiTestFixture.Callsign)!.Transponder.Code;

        Assert.Throws<InvalidOperationException>(engine.TickControllerAi);

        Assert.Empty(engine.ControllerAi!.Sink.DrainOutcomes());
        Assert.Equal(before, engine.FindAircraft(AiTestFixture.Callsign)!.Transponder.Code);
    }

    [Fact]
    public void Tick_RuleThrows_RecordsTheRuleAndForgetsWhatWasIssued()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa!);
        SimulationEngine engine = LoadScripted(
            _zoa!,
            ground,
            context => Issue(context, ground, "SQ 4321"),
            tower,
            context =>
            {
                context.CurrentRule = "probe-rule";
                Issue(context, tower, "SQ 4322");
                throw new InvalidOperationException("probe");
            }
        );

        Assert.Throws<InvalidOperationException>(engine.TickControllerAi);

        AiAnomalyEvent failed = Assert.Single(engine.Scenario!.AiAnomalies.Drain());
        Assert.Equal(
            (AiAnomalyKind.RuleFailed, tower.PositionId, "probe-rule", AiAnomalyEventKind.Opened),
            (failed.Kind, failed.PositionId, failed.SubjectKey, failed.Event)
        );
        Assert.Equal("probe-rule: InvalidOperationException: probe", failed.Detail);
        Assert.All(engine.ControllerAi!.Brains, brain => Assert.Equal(1, Assert.IsType<ScriptedBrain>(brain).Resets));

        Assert.Throws<InvalidOperationException>(engine.TickControllerAi);

        Assert.Empty(engine.Scenario.AiAnomalies.Drain());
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
        context.Sink.Issue(new AiCommandRequest(1, from, AiTestFixture.Callsign, canonical, new AiIntent("probe", ""), null));

    private sealed class ScriptedBrain(AiPositionConfig position, Action<AiTickContext> tick) : IPositionBrain
    {
        public AiPositionConfig Position => position;

        public int Resets { get; private set; }

        public void Tick(AiTickContext context) => tick(context);

        public void Reset() => Resets++;
    }

    private sealed class ResetCountingBrain(AiPositionConfig position) : IPositionBrain
    {
        public AiPositionConfig Position => position;

        public int Resets { get; private set; }

        public void Tick(AiTickContext context) { }

        public void Reset() => Resets++;
    }

    /// <summary>Every position is the AI's but the one a person holds now.</summary>
    private sealed class SwitchedStaffing(IReadOnlyList<AiPositionConfig> configured) : IAiStaffing
    {
        public string? Held { get; set; }

        public IReadOnlyList<AiPositionConfig> ActivePositions => [.. configured.Where(p => p.PositionId != Held)];

        public void Refresh() { }

        public bool IsHumanHeld(TrackOwner owner) => false;

        public bool IsHumanHeld(AiPositionConfig position) => position.PositionId == Held;

        public bool PersonWorksUnstaffedTower => false;

        public bool IsAssignedToHuman(string callsign) => false;
    }

    private sealed class ProbeBrain(AiPositionConfig position, List<string> order) : IPositionBrain
    {
        public AiPositionConfig Position => position;

        public void Tick(AiTickContext context) => order.Add(position.Callsign);

        public void Reset() { }
    }
}
