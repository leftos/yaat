using Xunit;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>An arrival to 28R at OAK and a departure from 10L, the other end.</summary>
public partial class LandingGateTests
{
    /// <summary>The interval behind a category C departure from the other end, from its liftoff (7110.65 3-9-6.j).</summary>
    private const double OtherEndWakeSeconds = 180;

    [Fact]
    public void ClearedOrRollingFromTheOtherEnd_IsOppositeDirection()
    {
        SimulationEngine engine = Load("OAK", OnFinal(Follower, "B738", "28R", 6), OnRunway(Leader, "B738", "10L"));
        Send(engine, Leader, "CTO");
        Assert.IsType<LinedUpAndWaitingPhase>(Find(engine, Leader).Phases!.CurrentPhase);
        AssertOnly(Evaluate(engine, "28R"), Opposite("3-9-6.j", null));

        AiTestFixture.TickUntil(engine, Leader, rolling => rolling.GroundSpeed >= 60, 60);
        AssertOnly(Evaluate(engine, "28R"), Opposite("3-9-6.j", null));
    }

    /// <summary>Gone from the runway, a B763 leaves its wake for the C172 on the final, until the interval has run.</summary>
    [Fact]
    public void HeavyDepartedFromTheOtherEnd_ClosesForItsWakeInterval()
    {
        SimulationEngine engine = Load("OAK", OnFinal(Follower, "C172", "28R", 9), OnRunway(Leader, "B763", "10L"));
        Send(engine, Leader, "CTO");
        double airborne = AiTestFixture
            .TickUntil(engine, Leader, flown => flown.LastRunwayUse?.AirborneAtSeconds is not null, 90)
            .LastRunwayUse!.AirborneAtSeconds!.Value;
        double opensAt = airborne + OtherEndWakeSeconds;
        AiTestFixture.Tick(engine, (int)(opensAt - 1 - engine.Scenario!.ElapsedSeconds));
        Assert.True(engine.Scenario.ElapsedSeconds < opensAt);
        AssertOnly(Evaluate(engine, "28R"), Opposite("3-9-6.j", opensAt));

        AiTestFixture.Tick(engine, 2);
        Assert.Empty(Evaluate(engine, "28R").Blocks);
    }

    private static GateBlock Opposite(string rule, double? opensAt) => new(GateBlockKind.OppositeDirection, Leader, rule, opensAt);
}
