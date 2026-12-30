using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.AiDelayedRefusalTests;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// An aircraft AI Ground has given up on: its pilot is told to stand by once per asking, and it stays flagged for a person until it
/// is out of the position's hands.
/// </summary>
public class GivenUpAircraftTests(ITestOutputHelper output)
{
    private const int Delay = 8;
    private const int GiveUpBudgetSeconds = 240;
    private const int AskingsBudgetSeconds = 1200;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    [Fact]
    public void GivenUpArrival_IsToldStandbyOncePerAsking_AndStaysFlagged()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        Stage stage = GivenUpArrival();
        Assert.Equal(3, stage.Refusals().Length);

        // The asking a standby answers is told by when the pilot last asked.
        var stoodBy = new List<double>();
        int said = stage.Sink.Standbys.Count;
        for (int second = 0; (second < AskingsBudgetSeconds) && (stoodBy.Count < 3); second++)
        {
            stage.Tick(1);
            if (stage.Sink.Standbys.Count > said)
            {
                said = stage.Sink.Standbys.Count;
                stoodBy.Add(stage.Arrival.PendingPilotRequest!.LastRequestedAtSeconds);
            }
        }

        output.WriteLine($"standbys answered the askings at {string.Join(", ", stoodBy.Select(at => $"{at:0} s"))}");
        Assert.True(stoodBy.Count >= 2, $"{stoodBy.Count} standbys in {AskingsBudgetSeconds} s");
        Assert.Equal(stoodBy.Distinct(), stoodBy);
        AiAnomalyEvent episode = Assert.Single(stage.Abandonments());
        Assert.Equal(AiAnomalyEventKind.Opened, episode.Event);
        Assert.StartsWith("TAXI ", episode.Detail, StringComparison.Ordinal);
        Assert.Contains(": Cannot find parking 'ZZ99'", episode.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AtAZeroDelay_TheDetailHoldsTheCommandAndTheReason()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        Stage stage = Ask(_zoa, Delay);
        stage.Engine.Scenario!.CommandRunDelayMinSeconds = 0;
        stage.Engine.Scenario.CommandRunDelayMaxSeconds = 1;

        // Every taxi draws no delay, so it is accepted and refused between the same two ticks of the brain.
        for (int second = 0; (second < GiveUpBudgetSeconds) && (stage.Abandonments().Length == 0); second++)
        {
            stage.Engine.World.ReactionDelayRng = DrawingZeroFirst();
            stage.Tick(1);
        }

        AiAnomalyEvent episode = Assert.Single(stage.Abandonments());
        Assert.StartsWith("TAXI ", episode.Detail, StringComparison.Ordinal);
        Assert.Contains(": Cannot find parking 'ZZ99'", episode.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void AtAStand_TheEpisodeCloses()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        Stage stage = GivenUpArrival();
        stage.Tick(5);
        Assert.Single(stage.Abandonments());

        // A person gives the brain's own taxi, which answers the request: still flagged on the way in.
        Assert.True(stage.Engine.SendCommand(stage.Callsign, stage.Sink.Worded[^1]).Success);
        stage.Tick(Delay + 2);
        Assert.Single(stage.Abandonments());
        // The other arrival stands in the way, so the person sets this one down on its stand.
        Assert.True(stage.Engine.SendCommand(stage.Callsign, $"WARPG @{stage.Stand}").Success);
        stage.Tick(2);

        Assert.IsType<AtParkingPhase>(stage.Arrival.Phases?.CurrentPhase);
        Assert.Equal([AiAnomalyEventKind.Opened, AiAnomalyEventKind.Closed], stage.Abandonments().Select(a => a.Event));
    }

    [Fact]
    public void GivenUpDepartureAtItsStand_IsStoodByAndStaysFlagged()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        (SimulationEngine engine, GroundBrain brain, NoSuchTaxiwayPushSink sink, List<AiAnomalyEvent> anomalies) = GivenUpDeparture();

        AiTestFixture.Tick(engine, 30);
        anomalies.AddRange(engine.Scenario!.AiAnomalies.Drain());
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.True(brain.Memos[AiTestFixture.Callsign].GaveUp);
        Assert.Equal(1, sink.Standbys);
        Assert.IsType<AtParkingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal(PilotPendingRequestKind.Pushback, aircraft.PendingPilotRequest!.Kind);
        AiAnomalyEvent episode = Assert.Single(anomalies, a => a.Kind == AiAnomalyKind.CommandAbandoned);
        Assert.Equal(AiAnomalyEventKind.Opened, episode.Event);
        Assert.StartsWith("PUSH ZZ99: ", episode.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void GivenUpDeparture_PushedByAPerson_KeepsItsOneEpisode()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        (SimulationEngine engine, _, _, List<AiAnomalyEvent> anomalies) = GivenUpDeparture();
        engine.Scenario!.CommandRunDelayMinSeconds = 5;
        engine.Scenario.CommandRunDelayMaxSeconds = 5;
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "PUSH B").Success);
        Assert.Single(aircraft.DeferredDispatches);

        for (int second = 0; (second < GiveUpBudgetSeconds) && (aircraft.Phases?.CurrentPhase is AtParkingPhase); second++)
        {
            AiTestFixture.Tick(engine, 1);
            anomalies.AddRange(engine.Scenario.AiAnomalies.Drain());
        }

        AiTestFixture.Tick(engine, 2);
        anomalies.AddRange(engine.Scenario.AiAnomalies.Drain());
        Assert.IsType<PushbackPhase>(aircraft.Phases?.CurrentPhase);
        AiAnomalyEvent episode = Assert.Single(anomalies, a => a.Kind == AiAnomalyKind.CommandAbandoned);
        Assert.Equal(AiAnomalyEventKind.Opened, episode.Event);
    }

    [Fact]
    public void StandbyOfARuleScope_LeavesTheCountOfRefusals()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        AircraftState aircraft = GroundRuleHarness.TickUntilHeard(engine, AiTestFixture.Callsign, PilotPendingRequestKind.Taxi, 15);
        var probe = new RuleProbe(engine, ground);
        var memo = new AiAircraftMemo();
        probe.Memos[aircraft.Callsign] = memo;
        double now = engine.Scenario!.ElapsedSeconds;
        var intent = new AiIntent("test", "stand by");
        memo.MarkIssued(new AiCommandRequest(1, ground, aircraft.Callsign, "TAXIAUTO 30", intent, null), now, 1);
        memo.Complete(success: false, now);

        PilotPendingRequest request = aircraft.PendingPilotRequest!;
        probe.Scope([aircraft], now).TryStandBy(aircraft, memo, null, intent, request);
        Assert.True(probe.Scope([aircraft], now + 60).TryStandBy(aircraft, memo, null, intent, request));
        memo.Complete(success: true, now + 60);

        Assert.Equal(1, memo.Rejections);
    }

    private (SimulationEngine Engine, GroundBrain Brain, NoSuchTaxiwayPushSink Sink, List<AiAnomalyEvent> Anomalies) GivenUpDeparture()
    {
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        string jet = AiTestFixture
            .ParkedAtOak.Replace("\"C172\"", "\"B738\"", StringComparison.Ordinal)
            .Replace("\"cruiseSpeed\": 100", "\"cruiseSpeed\": 430", StringComparison.Ordinal)
            .Replace("\"parking\": \"SIG1\"", "\"parking\": \"S7\"", StringComparison.Ordinal);
        SimulationEngine engine = AiTestFixture.Load(jet, _zoa!, 7, [ground]);
        var brain = new GroundBrain(ground);
        var sink = new NoSuchTaxiwayPushSink(engine);
        engine.ControllerAi = new AiControllerService(
            [brain],
            new HeadlessAiStaffing([ground], engine.Scenario!),
            sink,
            engine.Scenario!.ControllerAi!
        );
        var anomalies = new List<AiAnomalyEvent>();
        for (int second = 0; (second < AskingsBudgetSeconds) && (sink.Standbys == 0); second++)
        {
            AiTestFixture.Tick(engine, 1);
            anomalies.AddRange(engine.Scenario!.AiAnomalies.Drain());
        }

        return (engine, brain, sink, anomalies);
    }

    [Fact]
    public void GivenUpOnACrossing_OpensTheEpisode_AndSaysNothing()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 30").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.RunwayCrossing },
            900
        );
        var probe = new RuleProbe(engine, ground);
        var memo = new AiAircraftMemo();
        double now = engine.Scenario!.ElapsedSeconds;
        for (int attempt = 0; attempt <= AiAircraftMemo.MaxRetries; attempt++)
        {
            memo.MarkIssued(new AiCommandRequest(1, ground, aircraft.Callsign, "CROSS 28R", new AiIntent("test", "refused"), null), now, 1);
            memo.Complete(success: false, now);
        }

        memo.LastRefusal = "CROSS 28R: unable";
        probe.Memos[aircraft.Callsign] = memo;
        var rule = new GivenUpRule();

        rule.Evaluate(probe.Scope([aircraft], now));
        rule.Evaluate(probe.Scope([aircraft], now + 60));

        AiAnomalyEvent episode = Assert.Single(engine.Scenario.AiAnomalies.Drain(), a => a.Kind == AiAnomalyKind.CommandAbandoned);
        Assert.Equal((AiAnomalyEventKind.Opened, "CROSS 28R: unable"), (episode.Event, episode.Detail));
        Assert.Empty(probe.Sink.Issued);
    }

    private Stage GivenUpArrival()
    {
        Stage stage = Ask(_zoa!, Delay);
        for (int second = 0; (second < GiveUpBudgetSeconds) && !(stage.Sink.Taxis.Count == 3 && stage.Memo.GaveUp); second++)
        {
            stage.Tick(1);
        }

        Assert.True(stage.Memo.GaveUp);
        return stage;
    }

    /// <summary>The engine's own sink, which hears every push as one onto a taxiway that does not exist.</summary>
    private sealed class NoSuchTaxiwayPushSink(SimulationEngine engine) : IAiCommandSink
    {
        private readonly EngineAiCommandSink _inner = new(engine);

        public int Standbys { get; private set; }

        public void Issue(AiCommandRequest request)
        {
            Standbys += request.Canonical.StartsWith("STBY", StringComparison.Ordinal) ? 1 : 0;
            bool isPush = request.Canonical.StartsWith("PUSH", StringComparison.Ordinal);
            _inner.Issue(isPush ? request with { Canonical = "PUSH ZZ99" } : request);
        }

        public IReadOnlyList<AiCommandOutcome> DrainOutcomes() => _inner.DrainOutcomes();
    }
}
