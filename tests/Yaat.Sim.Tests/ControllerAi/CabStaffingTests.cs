using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>Who counts as working Local with AI Ground alone staffed, by whether the host says a person works an unstaffed tower.</summary>
public class CabStaffingTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public CabStaffingTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("OAK", true, true, "OAK_TWR")]
    [InlineData("OAK", false, false, null)]
    [InlineData("", true, false, null)]
    public void GroundAlone_LocalIsStaffed_WhenAPersonWorksTheTowerOfAToweredField(
        string airport,
        bool personWorksTower,
        bool staffed,
        string? towerCallsign
    )
    {
        if (_zoa is null)
        {
            return;
        }

        AiRuleScope scope = GroundScope(_zoa, personWorksTower);

        Assert.Equal(staffed, CabStaffing.LocalIsStaffed(scope, airport));
        Assert.Equal(towerCallsign, CabStaffing.TowerCallsign(scope, airport));
    }

    [Fact]
    public void WithNoArtccConfig_ThereIsNoTowerForAPersonToWork()
    {
        if (_zoa is null)
        {
            return;
        }

        AiRuleScope scope = GroundScope(_zoa, personWorksTower: true);
        scope.Tick.Scenario.ArtccConfig = null;

        Assert.False(CabStaffing.LocalIsStaffed(scope, "OAK"));
        Assert.Null(CabStaffing.TowerCallsign(scope, "OAK"));
    }

    private static AiRuleScope GroundScope(ArtccConfigRoot zoa, bool personWorksTower)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        var brain = new ContextBrain(ground);
        SimulationEngine engine = AiTestFixture.LoadWith(AiTestFixture.ParkedAtOak, zoa, 7, [ground], null, _ => brain);
        TowerWorkedStaffing.Install(engine, personWorksTower);
        AiTestFixture.Tick(engine, 1);
        AiTickContext context = brain.Seen ?? throw new InvalidOperationException("the controller AI did not tick");
        return new AiRuleScope
        {
            Tick = context,
            Position = ground,
            Jurisdiction = context.View.Jurisdiction(ground),
            Memos = new Dictionary<string, AiAircraftMemo>(StringComparer.Ordinal),
            Pacing = new AiPacing(1, ground.PositionId),
            Waits = new GroundWaitGraph(),
        };
    }

    private sealed class ContextBrain(AiPositionConfig position) : IPositionBrain
    {
        public AiTickContext? Seen { get; private set; }

        public AiPositionConfig Position => position;

        public void Tick(AiTickContext context) => Seen = context;

        public void Reset() { }
    }
}

/// <summary>The engine's own staffing, with the test's answer to whether a person works an unstaffed tower.</summary>
internal sealed class TowerWorkedStaffing(IAiStaffing inner, bool personWorksTower) : IAiStaffing
{
    public IReadOnlyList<AiPositionConfig> ActivePositions => inner.ActivePositions;

    public bool PersonWorksUnstaffedTower => personWorksTower;

    /// <summary>Puts it in place of the staffing of the engine's controller AI, whose brains and configuration stay.</summary>
    public static void Install(SimulationEngine engine, bool personWorksTower)
    {
        AiControllerService service = engine.ControllerAi!;
        engine.ControllerAi = new AiControllerService(
            service.Brains,
            new TowerWorkedStaffing(service.Staffing, personWorksTower),
            new EngineAiCommandSink(engine),
            service.Config
        );
    }

    public void Refresh() => inner.Refresh();

    public bool IsHumanHeld(TrackOwner owner) => inner.IsHumanHeld(owner);

    public bool IsHumanHeld(AiPositionConfig position) => inner.IsHumanHeld(position);

    public bool IsAssignedToHuman(string callsign) => inner.IsAssignedToHuman(callsign);
}
