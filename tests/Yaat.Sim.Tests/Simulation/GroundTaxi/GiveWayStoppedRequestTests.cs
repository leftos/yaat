using Xunit;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The call "holding for (traffic), it appears stopped, request instructions" is an open request of the pilot, to a solo student here: what
/// opens it, what answers it, and when it is asked again.
/// </summary>
public class GiveWayStoppedRequestTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public GiveWayStoppedRequestTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void StoppedTrafficCall_OpensARequest()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        StoppedGiveWayStage stage = Asked();

        PilotPendingRequest request = Assert.IsType<PilotPendingRequest>(stage.OpenRequest);
        Assert.Equal(PilotPendingRequestResponseState.None, request.ResponseState);
        Assert.Contains(StoppedGiveWayStage.StoppedCall, request.LastPilotLine, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RES")]
    [InlineData(StoppedGiveWayStage.AskerTaxi)]
    [InlineData("TAXIAUTO 28R")]
    [InlineData("HOLD")]
    [InlineData("GIVEWAY " + StoppedGiveWayStage.Traffic)]
    [InlineData("FOLLOWG " + StoppedGiveWayStage.Traffic)]
    public void Answer_ClosesTheRequest(string answer)
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        StoppedGiveWayStage stage = Asked();
        PilotPendingRequest request = Assert.IsType<PilotPendingRequest>(stage.OpenRequest);

        stage.Send(StoppedGiveWayStage.Asker, answer);

        Assert.Equal(PilotPendingRequestResponseState.Satisfied, request.ResponseState);
    }

    [Fact]
    public void Standby_KeepsTheRequestOpen()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        StoppedGiveWayStage stage = Asked();

        stage.Send(StoppedGiveWayStage.Asker, "STBY");

        Assert.Equal(PilotPendingRequestResponseState.Standby, stage.OpenRequest?.ResponseState);
    }

    [Fact]
    public void TrafficThatMovesOn_ClosesTheRequest()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        StoppedGiveWayStage stage = Asked();
        PilotPendingRequest request = Assert.IsType<PilotPendingRequest>(stage.OpenRequest);

        stage.Send(StoppedGiveWayStage.Traffic, "RES");
        stage.TickUntil(() => stage.TrafficNow.GroundSpeed > GiveWayConstants.StationarySpeedThresholdKts, "the traffic rolls");
        stage.Tick(1);

        Assert.Equal(HoldKind.GiveWay, stage.AskerNow.Ground.Hold?.Kind);
        Assert.Equal(PilotPendingRequestResponseState.Superseded, request.ResponseState);
    }

    [Fact]
    public void Unanswered_IsAskedAgainAfterTwoMinutes()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        StoppedGiveWayStage stage = Asked();

        stage.TickUntil(() => stage.Calls.Count > 1, "the pilot asks again");

        Assert.True(stage.Calls[1] - stage.Calls[0] >= PilotRequestTracker.NormalFollowUpDelaySeconds - 5, stage.SaidSoFar);
        Assert.True(stage.Calls[1] - stage.Calls[0] <= PilotRequestTracker.NormalFollowUpDelaySeconds + 15, stage.SaidSoFar);
    }

    [Fact]
    public void Answered_IsNotAskedAgain()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        StoppedGiveWayStage stage = Asked();
        Assert.NotNull(stage.OpenRequest);

        stage.Send(StoppedGiveWayStage.Asker, "HOLD");
        stage.Tick((int)(2 * PilotRequestTracker.NormalFollowUpDelaySeconds));

        Assert.Single(stage.Calls);
    }

    [Fact]
    public void RestoredSnapshot_KeepsTheRequestOpen()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        StoppedGiveWayStage stage = Asked();
        double askedAt = Assert.IsType<PilotPendingRequest>(stage.OpenRequest).FirstRequestedAtSeconds;

        stage.Engine.RestoreFromSnapshot(stage.Engine.CaptureSnapshot());
        stage.Tick(5);

        Assert.Equal(askedAt, stage.OpenRequest?.FirstRequestedAtSeconds);
    }

    /// <summary>A solo room in which the pilot has said on the air that the traffic appears stopped.</summary>
    private StoppedGiveWayStage Asked()
    {
        var stage = new StoppedGiveWayStage(_zoa!, [], position => new ObserverBrain(position));
        stage.Scenario.SoloTrainingMode = true;
        stage.StopTheTraffic(onTheRoute: false);
        stage.TickUntil(() => stage.Calls.Count > 0, "the pilot reports the traffic stopped");
        return stage;
    }
}
