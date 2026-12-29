using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>How long a taxi request may wait, acknowledged or not, before the Ground position reports it, on real KOAK data.</summary>
public class LongWaitRuleTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public LongWaitRuleTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// An arrival clear of the runway names no parking, so AI Ground has no taxi for it, and is told to stand by.
    /// </summary>
    [Fact]
    public void AnArrivalOnItsExit_ToldToStandBy_OpensAtThreeHundredSeconds_AndClosesOnTheTaxi()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        (SimulationEngine engine, AircraftState arrival, double asked) = ArrivalToldToStandBy(_zoa, ground);
        SimScenarioState scenario = engine.Scenario!;
        Assert.Equal(PilotPendingRequestResponseState.Standby, arrival.PendingPilotRequest!.ResponseState);

        while (scenario.ElapsedSeconds < asked + 299)
        {
            AiTestFixture.Tick(engine, 1);
        }

        Assert.Equal(asked, arrival.PendingPilotRequest!.FirstRequestedAtSeconds);
        Assert.IsNotType<AtParkingPhase>(arrival.Phases!.CurrentPhase);
        Assert.Empty(LongWaits(scenario));

        AiTestFixture.Tick(engine, 60);
        AiAnomalyEvent opened = Assert.Single(LongWaits(scenario));
        Assert.Equal((AiAnomalyEventKind.Opened, ground.PositionId, AiTestFixture.Callsign), (opened.Event, opened.PositionId, opened.SubjectKey));
        Assert.InRange(opened.AtSeconds, asked + LongWaitRule.ArrivalWaitSeconds, asked + LongWaitRule.ArrivalWaitSeconds + 1);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO @SIG1").Success);
        AiTestFixture.Tick(engine, 2);
        Assert.Equal(AiAnomalyEventKind.Closed, Assert.Single(LongWaits(scenario)).Event);
    }

    [Fact]
    public void AnAircraftOnItsStand_ToldToStandBy_OpensAtSixHundredSeconds()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState parked, RuleProbe probe) = AskedFromTheStand(_zoa);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "STBY").Success);
        double asked = parked.PendingPilotRequest!.FirstRequestedAtSeconds;
        var rule = new LongWaitRule();

        rule.Evaluate(probe.Scope([parked], asked + 599));
        Assert.Empty(LongWaits(engine.Scenario!));

        rule.Evaluate(probe.Scope([parked], asked + 600));
        Assert.Equal(AiAnomalyEventKind.Opened, Assert.Single(LongWaits(engine.Scenario!)).Event);
    }

    [Fact]
    public void ACallNotHeardYet_OpensNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState parked, RuleProbe probe) = AskedFromTheStand(_zoa);
        parked.PendingPilotRequest!.Unheard = true;
        parked.PendingPilotRequest.HeardAtSeconds = null;

        new LongWaitRule().Evaluate(probe.Scope([parked], parked.PendingPilotRequest.FirstRequestedAtSeconds + 900));

        Assert.Empty(LongWaits(engine.Scenario!));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AHeardRequest_WhoseNextCallIsGarbled_StaysOneEpisode(bool askedAfresh)
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        (SimulationEngine engine, AircraftState arrival, double asked) = ArrivalToldToStandBy(_zoa, ground);
        var probe = new RuleProbe(engine, ground);
        var rule = new LongWaitRule();
        double due = asked + LongWaitRule.ArrivalWaitSeconds;
        arrival.PendingPilotRequest!.Unheard = false;
        arrival.PendingPilotRequest.HeardAtSeconds = asked;
        rule.Evaluate(probe.Scope([arrival], due));
        Assert.Equal(AiAnomalyEventKind.Opened, Assert.Single(LongWaits(engine.Scenario!)).Event);

        if (askedAfresh)
        {
            RecordTaxiIn(arrival, due);
        }

        arrival.PendingPilotRequest!.Unheard = true;
        rule.Evaluate(probe.Scope([arrival], due + 1));
        arrival.PendingPilotRequest!.Unheard = false;
        rule.Evaluate(probe.Scope([arrival], due + 2));

        Assert.Empty(LongWaits(engine.Scenario!));
    }

    /// <summary>An arrival clear of the runway, naming no parking, that Ground has told to stand by; and when it asked.</summary>
    private static (SimulationEngine Engine, AircraftState Arrival, double Asked) ArrivalToldToStandBy(ArtccConfigRoot zoa, AiPositionConfig ground)
    {
        SimulationEngine engine = AiTestFixture.LoadWith(AiTestFixture.OnFinalAtOak, zoa, 7, [ground], null, p => new GroundBrain(p));
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CLAND").Success);
        AircraftState arrival = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi },
            500
        );
        double asked = engine.Scenario!.ElapsedSeconds;
        RecordTaxiIn(arrival, asked);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "STBY").Success);
        return (engine, arrival, asked);
    }

    private static void RecordTaxiIn(AircraftState arrival, double now) =>
        PilotRequestTracker.RecordRequest(
            arrival,
            PilotPendingRequestKind.Taxi,
            now,
            new PilotSpeechText("Oakland Ground, clear of 28R, request taxi to parking.", "…"),
            PilotRequestContext.TaxiIn("Oakland Ground", null)
        );

    /// <summary>A departure on its stand with the taxi request its own call opened, and Ground's rule scopes over it.</summary>
    private static (SimulationEngine Engine, AircraftState Parked, RuleProbe Probe) AskedFromTheStand(ArtccConfigRoot zoa)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, zoa, 7, [ground]);
        AircraftState parked = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi },
            15
        );
        Assert.IsType<AtParkingPhase>(parked.Phases!.CurrentPhase);
        return (engine, parked, new RuleProbe(engine, ground));
    }

    private static List<AiAnomalyEvent> LongWaits(SimScenarioState scenario) =>
        [.. scenario.AiAnomalies.Drain().Where(e => e.Kind == AiAnomalyKind.LongWait)];
}
