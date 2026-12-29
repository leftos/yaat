using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>What a throwing rule leaves of the AI's memory, which rule each brain names for it, and that every anomaly has words.</summary>
public class RuleFaultTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public RuleFaultTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Tick_RuleThrowsEverySecond_AStandingKnowledgeConflictIsRecordedOnce()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        var decisions = new List<RunwayUseDecision?>();
        SimulationEngine engine = LoadAskingForTheRunway(_zoa!, decisions, throwsOnTick: _ => true);
        SimScenarioState scenario = engine.Scenario!;
        scenario.ControllerAi = new ControllerAiConfig
        {
            Seed = 7,
            EnabledPositionIds = scenario.ControllerAi!.EnabledPositionIds,
            RoleOverrides = AiTestFixture.NoOverrides,
            RunwayInUse = null,
            RunwayConfigurations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["KSFO"] = "SFOE" },
        };
        engine.World.Weather = new WeatherProfile { Precipitation = "RA", WindLayers = [new WindLayer { Direction = 300, Speed = 9 }] };

        for (int tick = 0; tick < 3; tick++)
        {
            Assert.Throws<InvalidOperationException>(engine.TickControllerAi);
        }

        Assert.Equal(3, decisions.Count);
        Assert.Single(scenario.AiAnomalies.Drain(), e => e.Kind == AiAnomalyKind.KnowledgeConflict);
    }

    [Fact]
    public void Tick_RuleThrowsOnce_TheHeldRunwayChoiceSurvives()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        var decisions = new List<RunwayUseDecision?>();
        SimulationEngine engine = LoadAskingForTheRunway(_zoa!, decisions, throwsOnTick: tick => tick == 1);

        Assert.Throws<InvalidOperationException>(engine.TickControllerAi);
        engine.TickControllerAi();

        Assert.Equal(2, decisions.Count);
        Assert.NotNull(decisions[0]);
        Assert.Same(decisions[0], decisions[1]);
    }

    [Theory]
    [InlineData(ControlRole.Ground)]
    [InlineData(ControlRole.Local)]
    [InlineData(null)]
    public void Brain_AWatchdogThrows_IsNamed(ControlRole? role)
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        SimulationEngine engine = LoadParked(_zoa!);
        IPositionBrain brain = BrainOf(_zoa!, role);

        Assert.Equal(new ConflictAlertInAiJurisdictionRule().Name, RuleBlamedFor(brain, ContextOf(engine, brain, conflicts: [null!])));
    }

    [Fact]
    public void GroundBrain_ServingATaxiRequestThrows_NamesTheServingRule()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        SimulationEngine engine = LoadParked(_zoa!);
        AircraftState asker = engine.FindAircraft(AiTestFixture.Callsign)!;
        GroundRuleHarness.AskedAt(asker, PilotPendingRequestKind.Taxi, 0);
        engine.World.Weather = new WeatherProfile { WindLayers = [null!] };
        IPositionBrain brain = BrainOf(_zoa!, ControlRole.Ground);

        Assert.Equal(new AnswerTaxiOutRule().Name, RuleBlamedFor(brain, ContextOf(engine, brain, conflicts: [])));
    }

    [Fact]
    public void GroundBrain_RankingTheQueueThrows_NamesNoRule()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        SimulationEngine engine = LoadParked(_zoa!);
        IPositionBrain brain = BrainOf(_zoa!, ControlRole.Ground);
        AiTickContext context = ContextOf(engine, brain, conflicts: []);
        BreakTheTaxiRoute(engine);

        Assert.Null(RuleBlamedFor(brain, context));
    }

    [Fact]
    public void LocalBrain_HandingToDepartureThrows_NamesThatRule()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        SimulationEngine engine = LoadParked(_zoa!);
        IPositionBrain brain = BrainOf(_zoa!, ControlRole.Local);
        AiTickContext context = ContextOf(engine, brain, conflicts: []);
        BreakTheTaxiRoute(engine);

        Assert.Equal(new HandToDepartureRule().Name, RuleBlamedFor(brain, context));
    }

    [Fact]
    public void LocalBrain_ApprovingACrossingThrows_NamesThatRule()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        SimulationEngine engine = LoadParked(_zoa!);
        IPositionBrain brain = BrainOf(_zoa!, ControlRole.Local);
        AiTickContext context = ContextOf(engine, brain, conflicts: []);
        context.Coordination.Request(
            new CoordinatedCrossing
            {
                Callsign = AiTestFixture.Callsign,
                BarNodeId = 1,
                Airport = "OAK",
                RunwayEnd = "28R",
                PointName = "B",
                RequestedByPositionId = TestAiPositions.OakGround(_zoa!).PositionId,
                RequestedAtSeconds = 0,
            }
        );
        BreakTheTaxiRoute(engine);

        Assert.Equal(new ApproveCrossingRule().Name, RuleBlamedFor(brain, context));
    }

    [Fact]
    public void Report_EveryAnomalyKindHasWordsOfItsOwn()
    {
        const string position = "OAK_GND";
        AiAnomalyKind[] kinds = Enum.GetValues<AiAnomalyKind>();

        AiAnomalyReport[] reports =
        [
            .. kinds.Select(k => AiAnomalyReport.Of(new AiAnomalyEvent(k, "p", "s", AiAnomalyEventKind.Instant, 0, null, ""))),
        ];

        Assert.All(reports, report => Assert.Matches($"^{position}: \\S.*[^:\\s]$", report.Line(position)));
        Assert.All(reports, report => Assert.StartsWith($"AI {report.Line(position)}", report.Note(position), StringComparison.Ordinal));
        Assert.Equal(kinds.Length, reports.Select(report => report.Line(position)).Distinct(StringComparer.Ordinal).Count());
    }

    /// <summary>
    /// AI Ground asks for OAK's runway in use every tick, then AI Tower throws on the ticks (from 1)
    /// <paramref name="throwsOnTick"/> picks.
    /// </summary>
    private static SimulationEngine LoadAskingForTheRunway(ArtccConfigRoot zoa, List<RunwayUseDecision?> decisions, Func<int, bool> throwsOnTick)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(zoa);
        return AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak,
            zoa,
            7,
            [ground, tower],
            null,
            position => new ScriptedBrain(
                position,
                context =>
                {
                    if (position == ground)
                    {
                        decisions.Add(context.RunwayInUse.For("OAK", context, ground.PositionId));
                    }
                    else if (throwsOnTick(decisions.Count))
                    {
                        throw new InvalidOperationException("probe");
                    }
                }
            )
        );
    }

    private static SimulationEngine LoadParked(ArtccConfigRoot zoa) => AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, 7, []);

    /// <summary>The real brain of the role at OAK; the observer, on Ground's position, for none.</summary>
    private static IPositionBrain BrainOf(ArtccConfigRoot zoa, ControlRole? role) =>
        role switch
        {
            ControlRole.Ground => new GroundBrain(TestAiPositions.OakGround(zoa)),
            ControlRole.Local => new LocalBrain(TestAiPositions.OakTower(zoa)),
            null => new ObserverBrain(TestAiPositions.OakGround(zoa)),
            _ => throw new ArgumentOutOfRangeException(nameof(role), role, "No brain of its own"),
        };

    private static AiTickContext ContextOf(SimulationEngine engine, IPositionBrain brain, IReadOnlyList<ActiveConflict> conflicts) =>
        AiTestFixture.Context(
            engine,
            [engine.FindAircraft(AiTestFixture.Callsign)!],
            [brain.Position],
            now: 60,
            conflicts,
            new RecordingAiCommandSink()
        );

    /// <summary>Gives the parked aircraft a taxi route whose one segment is missing, which no rule that reads a route survives.</summary>
    private static void BreakTheTaxiRoute(SimulationEngine engine) =>
        engine.FindAircraft(AiTestFixture.Callsign)!.Ground.AssignedTaxiRoute = new TaxiRoute { Segments = [null!], HoldShortPoints = null! };

    private static string? RuleBlamedFor(IPositionBrain brain, AiTickContext context)
    {
        context.CurrentRule = "no brain has run";
        Assert.ThrowsAny<Exception>(() => brain.Tick(context));
        return context.CurrentRule;
    }

    private sealed class ScriptedBrain(AiPositionConfig position, Action<AiTickContext> tick) : IPositionBrain
    {
        public AiPositionConfig Position => position;

        public void Tick(AiTickContext context) => tick(context);

        public void Reset() { }
    }
}
