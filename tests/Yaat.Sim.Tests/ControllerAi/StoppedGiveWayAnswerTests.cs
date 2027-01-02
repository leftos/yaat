using Xunit;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Vnas;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>AI Ground, on the real engine, answers a pilot who says that the traffic he gives way to appears stopped.</summary>
public class StoppedGiveWayAnswerTests
{
    /// <summary>Half of both C172s' spans and the wingtip buffer, feet, rounded up.</summary>
    private const double RoomFt = 62;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public StoppedGiveWayAnswerTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void StoppedClearOfTheRoute_IsToldToGoOn(int delaySeconds)
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        StoppedGiveWayStage stage = Staffed();
        stage.StopTheTraffic(onTheRoute: false);
        Assert.True(stage.TrafficToTheRouteFt() > 250, $"test setup: the traffic stands {stage.TrafficToTheRouteFt():F0} ft from the route");
        stage.Scenario.CommandRunDelayMinSeconds = delaySeconds;
        stage.Scenario.CommandRunDelayMaxSeconds = delaySeconds;

        stage.Tick(100);

        Assert.True(stage.Answers is ["RES"], stage.SaidSoFar);
        Assert.Null(stage.AskerNow.Ground.Hold);
        Assert.True(stage.AskerNow.GroundSpeed > 1, stage.SaidSoFar);
    }

    [Fact]
    public void StoppedOnTheRoute_StandsByOnce()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        StoppedGiveWayStage stage = Staffed();
        stage.StopTheTraffic(onTheRoute: true);

        stage.Tick(140);

        Assert.True(
            stage.TrafficToTheRouteFt() < RoomFt,
            $"test setup: the traffic stands {stage.TrafficToTheRouteFt():F0} ft from the route\n{stage.SaidSoFar}"
        );
        Assert.True((stage.Answers.Count == 1) && IsStandby(stage.Answers[0]), stage.SaidSoFar);
        Assert.Equal(HoldKind.GiveWay, stage.AskerNow.Ground.Hold?.Kind);
    }

    private StoppedGiveWayStage Staffed() => new(_zoa!, [TestAiPositions.OakGround(_zoa!)], position => new GroundBrain(position));
}
