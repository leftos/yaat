using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>A bare RES of an AI position to a pilot who has reported the traffic of his GIVEWAY stopped, once his reaction delay is over.</summary>
public class StoppedGiveWayReleaseTests
{
    private const int DelaySeconds = 10;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public StoppedGiveWayReleaseTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void AiResume_ToAReportedGiveWay_TakesEffectAfterTheDelay()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        StoppedGiveWayStage stage = ToldToResume();
        Assert.Equal(HoldKind.GiveWay, stage.AskerNow.Ground.Hold?.Kind);

        stage.Tick(DelaySeconds + 2);

        Assert.Null(stage.AskerNow.Ground.Hold);
    }

    [Fact]
    public void AiResume_IsDroppedWhenAHoldCameMeanwhile()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        StoppedGiveWayStage stage = ToldToResume();
        // Put in place directly: a HOLD sent as a command may also take the waiting RES away, which would leave nothing to judge.
        stage.AskerNow.Ground.Hold = HoldDirective.HoldPosition;

        stage.Tick(DelaySeconds + 2);

        Assert.Empty(stage.AskerNow.DeferredDispatches);
        Assert.Equal(HoldKind.HoldPosition, stage.AskerNow.Ground.Hold?.Kind);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AiResume_ClearsOnlyTheGiveWay(bool holdShortAhead)
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        StoppedGiveWayStage stage = Reported(ground);
        if (holdShortAhead)
        {
            stage.Scenario.CommandRunDelayMinSeconds = 0;
            stage.Scenario.CommandRunDelayMaxSeconds = 0;
            stage.Send(StoppedGiveWayStage.Asker, "HS C");
            stage.Scenario.CommandRunDelayMinSeconds = DelaySeconds;
            stage.Scenario.CommandRunDelayMaxSeconds = DelaySeconds;
        }

        var request = new AiCommandRequest(1, ground, StoppedGiveWayStage.Asker, "RES", new AiIntent("test", "test"), null);
        string words = Assert.IsType<PilotSpeechText>(TransmissionWords.For(stage.Engine, request)).Terminal;
        CommandResult result = stage.Engine.DispatchAiCommand(ground, StoppedGiveWayStage.Asker, "RES");

        Assert.True(result.Success, result.Message);
        Assert.Null(result.PilotReadback);
        Assert.DoesNotContain("15", words, StringComparison.Ordinal);
        Assert.DoesNotContain("28", words, StringComparison.Ordinal);
        stage.Tick(DelaySeconds + 2);
        Assert.Null(stage.AskerNow.Ground.Hold);
        if (holdShortAhead)
        {
            stage.TickUntil(() => stage.AskerNow.Phases?.CurrentPhase is HoldingShortPhase, "the asker holds short of C");
        }
    }

    /// <summary>The pilot has reported the traffic stopped, was told RES by AI Ground, and is still reacting.</summary>
    private StoppedGiveWayStage ToldToResume()
    {
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        StoppedGiveWayStage stage = Reported(ground);
        Assert.True(stage.Engine.DispatchAiCommand(ground, StoppedGiveWayStage.Asker, "RES").Success);
        Assert.Single(stage.AskerNow.DeferredDispatches);
        return stage;
    }

    /// <summary>The pilot has reported the traffic stopped, and reacts to what AI Ground says after a delay.</summary>
    private StoppedGiveWayStage Reported(AiPositionConfig ground)
    {
        var stage = new StoppedGiveWayStage(_zoa!, [ground], position => new ObserverBrain(position));
        stage.StopTheTraffic(onTheRoute: false);
        stage.TickUntil(() => stage.AskerNow.Ground.GiveWayStoppedTrafficReported, "the traffic is reported stopped");
        stage.Scenario.CommandRunDelayMinSeconds = DelaySeconds;
        stage.Scenario.CommandRunDelayMaxSeconds = DelaySeconds;
        return stage;
    }
}
