using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi.Gates;

/// <summary>A departure that rolls or has lifted off ahead of the arrival, and what else is on the runway's surface.</summary>
public partial class LandingGateTests
{
    /// <summary>What a category III arrival needs of the departure ahead at the landing threshold (7110.65 3-10-3.a.2).</summary>
    private const double RequiredFt = 6000;

    private const double SpareSeconds = 10;

    /// <summary>
    /// Asked in the middle of a B738's roll, about arrivals that reach the threshold just after and just before the separation and its
    /// spare. The time given is held against the engine's own run: never early, and not much late.
    /// </summary>
    [Theory]
    [InlineData(20, true)]
    [InlineData(21, false)]
    public void RollingDeparture_IsOpenWhenTheArrivalComesLateEnough(int clearedAfterSeconds, bool open)
    {
        SimulationEngine engine = Load("SFO", OnFinal(Follower, "B738", "28R", 3), OnRunway(Leader, "B738", "28R"));
        AiTestFixture.Tick(engine, clearedAfterSeconds);
        Send(engine, Leader, "CTO");
        AircraftState leader = AiTestFixture.TickUntil(engine, Leader, rolling => rolling.GroundSpeed >= 60, 60);
        Assert.True(leader.IsOnGround);

        LandingQuestion question = Question(engine, "28R");
        double separation = Assert.IsType<LandingLeader.RollingDeparture>(Assert.Single(question.Ahead)).SeparationSeconds!.Value;
        double arrives = question.Follower.SecondsToThreshold!.Value;
        GateResult result = Evaluate(engine, "28R");

        double asked = engine.Scenario!.ElapsedSeconds;
        AiTestFixture.TickUntil(engine, Leader, flown => !flown.IsOnGround && (PastTheLandingThresholdFt(engine, flown) >= RequiredFt), 90);
        double flownIn = engine.Scenario.ElapsedSeconds - asked;
        _output.WriteLine($"separation given {separation:F0} s, flown {flownIn:F0} s; the arrival comes in {arrives:F1} s");

        Assert.InRange(separation, flownIn, flownIn + 3);
        Assert.InRange(arrives - (separation + SpareSeconds), open ? 0 : -1.5, open ? 1.5 : 0);
        if (open)
        {
            Assert.Empty(result.Blocks);
            Assert.Equal([Leader], result.TrafficToTell);
        }
        else
        {
            AssertOnly(result, PrecedingDeparture(asked + separation));
        }
    }

    [Fact]
    public void DepartureAirborneWithItsDistance_IsNoLongerTraffic()
    {
        SimulationEngine engine = Load("SFO", OnFinal(Follower, "B738", "28R", 5), OnRunway(Leader, "B738", "28R"));
        Send(engine, Leader, "CTO");
        AiTestFixture.TickUntil(engine, Leader, flown => !flown.IsOnGround && (PastTheLandingThresholdFt(engine, flown) >= RequiredFt), 90);
        GateResult result = Evaluate(engine, "28R");
        Assert.Empty(result.Blocks);
        Assert.Empty(result.TrafficToTell);
    }

    /// <summary>A C172 told to turn once off the ground has not the distance yet, and is out of the way as soon as it has turned.</summary>
    [Fact]
    public void DepartureTurnedAway_IsNoLongerTraffic()
    {
        SimulationEngine engine = Load("SFO", OnFinal(Follower, "B738", "28R", 5), OnRunway(Leader, "C172", "28R"));
        Send(engine, Leader, "CTO");
        AiTestFixture.TickUntil(engine, Leader, flown => !flown.IsOnGround, 60);
        Send(engine, Leader, "FH 010");
        Assert.IsType<LandingLeader.RollingDeparture>(Assert.Single(Question(engine, "28R").Ahead));

        RunwayInfo runway = Inputs(engine, "28R").Runway;
        AircraftState turned = AiTestFixture.TickUntil(engine, Leader, flown => GateTraffic.HasTurnedAway(flown, runway), 60);
        double pastFt = PastTheLandingThresholdFt(engine, turned);
        Assert.True(pastFt < RequiredFt, $"turned away {pastFt:F0} ft past the threshold");
        GateResult result = Evaluate(engine, "28R");
        Assert.Empty(result.Blocks);
        Assert.Empty(result.TrafficToTell);
    }

    [Fact]
    public void RejectedTakeoff_OccupiesTheRunway_RollingAndStopped()
    {
        SimulationEngine engine = Load("SFO", OnFinal(Follower, "B738", "28R", 6), OnRunway(Leader, "B738", "28R"));
        Send(engine, Leader, "CTO");
        AiTestFixture.TickUntil(engine, Leader, rolling => rolling.GroundSpeed >= 60, 60);
        Send(engine, Leader, "CTOC");
        Assert.IsType<RejectedTakeoffPhase>(Find(engine, Leader).Phases!.CurrentPhase);
        AssertOnly(Evaluate(engine, "28R"), Occupied());

        AiTestFixture.TickUntil(engine, Leader, stopped => stopped.Phases?.CurrentPhase is HoldingInPositionPhase, 60);
        AssertOnly(Evaluate(engine, "28R"), Occupied());
    }

    /// <summary>Short of the landing threshold it is an arrival still, and no departure; past it, it is one (7110.65 3-8-2).</summary>
    [Fact]
    public void GoAroundPastTheThreshold_IsADepartureAhead()
    {
        SimulationEngine engine = Load("SFO", OnFinal(Follower, "B738", "28R", 5), OnFinal(Leader, "B738", "28R", 1.5));
        Send(engine, Leader, "GA");
        AiTestFixture.Tick(engine, 1);
        Assert.IsType<GoAroundPhase>(Find(engine, Leader).Phases!.CurrentPhase);
        Assert.Empty(Question(engine, "28R").Ahead);

        AiTestFixture.TickUntil(engine, Leader, over => PastTheLandingThresholdFt(engine, over) > 0, 90);
        LandingQuestion question = Question(engine, "28R");
        double separation = Assert.IsType<LandingLeader.RollingDeparture>(Assert.Single(question.Ahead)).SeparationSeconds!.Value;
        double expected =
            (RequiredFt - PastTheLandingThresholdFt(engine, Find(engine, Leader))) / (Find(engine, Leader).GroundSpeed * GateTiming.KtSecondsToFt);
        Assert.Equal(Math.Ceiling(expected), separation);
    }

    /// <summary>Its second roll is not projected, so nothing says when it will have its distance.</summary>
    [Fact]
    public void TouchAndGoOnTheGround_ClosesWithNoTime()
    {
        SimulationEngine engine = Load("OAK", OnFinal(Follower, "C172", "28R", 5), OnFinal(Leader, "C172", "28R", 1.5));
        Send(engine, Leader, "TG");
        AiTestFixture.TickUntil(engine, Leader, down => down.IsOnGround && (down.Phases?.CurrentPhase is TouchAndGoPhase), 180);
        AssertOnly(Evaluate(engine, "28R"), PrecedingDeparture(null));
    }

    [Fact]
    public void LanderWithAClearTime_IsTrafficTheArrivalIsToldOf()
    {
        SimulationEngine engine = Load("OAK", OnFinal(Follower, "C172", "28R", 5), OnFinal(Leader, "C172", "28R", 1.5));
        Send(engine, Leader, "CLAND");
        AiTestFixture.TickUntil(
            engine,
            Leader,
            down => down.IsOnGround && (LanderClear.SecondsToClear(down, Inputs(engine, "28R")) is not null),
            240
        );
        SurfaceUse use = Assert.Single(Question(engine, "28R").Surface);
        Assert.Equal(SurfaceUseKind.LanderOnPavement, use.Kind);
        Assert.Equal(LanderClear.SecondsToClear(Find(engine, Leader), Inputs(engine, "28R")), use.ClearSeconds);
        GateResult result = Evaluate(engine, "28R");
        Assert.Empty(result.Blocks);
        Assert.Equal([Leader], result.TrafficToTell);
    }

    private static double PastTheLandingThresholdFt(SimulationEngine engine, AircraftState aircraft)
    {
        GateInputs inputs = Inputs(engine, "28R");
        return GateTraffic.AlongFt(aircraft.Position, inputs.Runway) - LandingThreshold.DisplacementFt(inputs.Runway, inputs.Layout);
    }

    private static GateBlock PrecedingDeparture(double? opensAt) => new(GateBlockKind.PrecedingDeparture, Leader, "3-10-3.a.2", opensAt);

    private static GateBlock Occupied() => new(GateBlockKind.RunwayOccupied, Leader, "3-10-3.a.1", null);
}
