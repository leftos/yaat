using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The controller AI acts on a pilot's request from when its call was heard, the end of its clean airing
/// (<see cref="PilotPendingRequest.IsHeardBy"/>), not from when the pilot queued it. Aircraft parked on OAK's real layout call
/// on a frequency the test drains by its own clock, and the rules run over the same clock.
/// </summary>
public sealed class HeardRequestTests
{
    private const string Other = "N738SP";
    private const string Facility = "Oakland Ground";

    private readonly ArtccConfigRoot _zoa = TestArtccConfig.LoadZoa() ?? throw new InvalidOperationException("ZOA config is missing");

    public HeardRequestTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void TaxiCallQueuedBehindALongTransmission_IsAnsweredAThinkTimeAfterItsAiringEnds() =>
        AssertAnsweredAThinkTimeAfterItsAiring(AiTestFixture.ParkedAtOak, PilotPendingRequestKind.Taxi, new AnswerTaxiOutRule(), "TAXI ");

    [Fact]
    public void PushbackCallQueuedBehindALongTransmission_IsAnsweredAThinkTimeAfterItsAiringEnds() =>
        AssertAnsweredAThinkTimeAfterItsAiring(JetOnS7, PilotPendingRequestKind.Pushback, new PushOffStandRule(), "PUSH ");

    [Fact]
    public void TwoRequests_AreServedInTheOrderTheyWereHeard_NotAsked()
    {
        (SimulationEngine engine, AiPositionConfig ground) = Loaded(TwoParked);
        AircraftState heardFirst = Aircraft(engine, Other);
        AircraftState askedFirst = Aircraft(engine, AiTestFixture.Callsign);
        PilotPendingRequest heardFirstRequest = Call(heardFirst, PilotPendingRequestKind.Taxi, 5);
        Drain(engine, 5);
        PilotPendingRequest askedFirstRequest = Call(askedFirst, PilotPendingRequestKind.Taxi, 0);
        double bothHeard = Math.Max(DrainUntilHeard(engine, heardFirstRequest, 6), DrainUntilHeard(engine, askedFirstRequest, 6));
        Assert.True(heardFirstRequest.HeardAtSeconds < askedFirstRequest.HeardAtSeconds);
        var probe = new RuleProbe(engine, ground);
        var rule = new AnswerTaxiOutRule();

        // Both think times are over by the first pass, so only the queue's order decides who is answered on the second.
        double now = Math.Ceiling(bothHeard) + AiPacing.ThinkMaxSeconds;
        rule.Evaluate(probe.Scope([askedFirst, heardFirst], now));
        Assert.Empty(probe.Sink.Issued);
        rule.Evaluate(probe.Scope([askedFirst, heardFirst], now + 1));

        Assert.Equal(heardFirst.Callsign, Assert.Single(probe.Sink.Issued).Callsign);
    }

    [Fact]
    public void UnansweredRequest_OpensOnlyForAReAskMadeAfterTheCallWasHeard()
    {
        (SimulationEngine engine, AiPositionConfig ground) = Loaded(AiTestFixture.ParkedAtOak);
        AircraftState aircraft = Aircraft(engine, AiTestFixture.Callsign);
        Block(engine, aircraft, 150);
        PilotPendingRequest request = Call(aircraft, PilotPendingRequestKind.Taxi, 0);
        Drain(engine, 0);
        ReAsk(aircraft, request.NextFollowUpDueSeconds);
        double firstReAsk = request.LastRequestedAtSeconds;
        var probe = new RuleProbe(engine, ground);
        var rule = new UnansweredPilotRequestRule();

        rule.Evaluate(probe.Scope([aircraft], firstReAsk + 1));
        Assert.False(Unanswered(engine, ground), "opened before the call was heard");

        double heardAt = DrainUntilHeard(engine, request, (int)firstReAsk);
        Assert.True(firstReAsk < heardAt, $"re-asked at {firstReAsk}, heard at {heardAt}");
        rule.Evaluate(probe.Scope([aircraft], heardAt + 1));
        Assert.False(Unanswered(engine, ground), "opened for a re-ask made before the call was heard");

        ReAsk(aircraft, request.NextFollowUpDueSeconds);
        Assert.True(request.LastRequestedAtSeconds > heardAt);
        rule.Evaluate(probe.Scope([aircraft], request.LastRequestedAtSeconds + 1));
        Assert.True(Unanswered(engine, ground), "a re-ask made after the call was heard opened nothing");
    }

    [Fact]
    public void UnansweredRequest_StaysOneWarningThroughAGarbledRepeat()
    {
        (SimulationEngine engine, AiPositionConfig ground) = Loaded(AiTestFixture.ParkedAtOak);
        AircraftState aircraft = Aircraft(engine, AiTestFixture.Callsign);
        PilotPendingRequest request = Call(aircraft, PilotPendingRequestKind.Taxi, 0);
        DrainUntilHeard(engine, request, 0);
        ReAsk(aircraft, request.NextFollowUpDueSeconds);
        double askedAgain = request.LastRequestedAtSeconds;
        var probe = new RuleProbe(engine, ground);
        var rule = new UnansweredPilotRequestRule();

        rule.Evaluate(probe.Scope([aircraft], askedAgain + 1));
        Assert.Equal(AiAnomalyEventKind.Opened, Assert.Single(UnansweredEvents(engine)).Event);

        request.Unheard = true;
        rule.Evaluate(probe.Scope([aircraft], askedAgain + 2));

        Assert.Empty(UnansweredEvents(engine));
        Assert.True(Unanswered(engine, ground), "the garbled repeat closed the warning");
    }

    [Fact]
    public void RequestWithNoRecordedAiring_StaysHeardThroughAGarbledRepeat()
    {
        (SimulationEngine engine, AiPositionConfig ground) = Loaded(TwoParked);
        AircraftState aircraft = Aircraft(engine, AiTestFixture.Callsign);
        AircraftState other = Aircraft(engine, Other);
        PilotPendingRequest request = RecordUnqueued(aircraft);
        RecordUnqueued(other);
        double askedAgain = request.NextFollowUpDueSeconds;
        ReAsk(aircraft, askedAgain);
        ReAsk(other, askedAgain);
        var probe = new RuleProbe(engine, ground);
        var unanswered = new UnansweredPilotRequestRule();
        unanswered.Evaluate(probe.Scope([aircraft], askedAgain));
        Assert.Equal(AiAnomalyEventKind.Opened, Assert.Single(UnansweredEvents(engine)).Event);

        int seed = CollisionSeed([.. aircraft.PendingPilotTransmissions, .. other.PendingPilotTransmissions], askedAgain, aircraft);
        engine.World.DrainReadyPilotTransmissions(askedAgain, seed, studentPosition: null, radioCollisions: true);
        Assert.True(request.Unheard);

        Assert.True(request.HasBeenHeardBy(askedAgain + 1));
        unanswered.Evaluate(probe.Scope([aircraft], askedAgain + 1));
        Assert.Empty(UnansweredEvents(engine));
        Assert.True(Unanswered(engine, ground), "the garbled repeat closed the warning");
        new LongWaitRule().Evaluate(probe.Scope([aircraft], LongWaitRule.WaitSeconds));
        Assert.True(engine.Scenario!.AiAnomalies.IsOpen(AiAnomalyKind.LongWait, ground.PositionId, AiTestFixture.Callsign));
    }

    [Fact]
    public void RequestGarbledEveryTimeSoFar_OpensNoUnansweredWarning()
    {
        (SimulationEngine engine, AiPositionConfig ground) = Loaded(AiTestFixture.ParkedAtOak);
        AircraftState aircraft = Aircraft(engine, AiTestFixture.Callsign);
        PilotPendingRequest request = Call(aircraft, PilotPendingRequestKind.Taxi, 0);
        // As a garbled airing leaves it: the line off the pilot's queue, the request still unheard.
        aircraft.PendingPilotTransmissions.Clear();
        request.Unheard = true;
        ReAsk(aircraft, request.NextFollowUpDueSeconds);
        var probe = new RuleProbe(engine, ground);

        new UnansweredPilotRequestRule().Evaluate(probe.Scope([aircraft], request.LastRequestedAtSeconds + 1));

        Assert.Null(request.HeardAtSeconds);
        Assert.Empty(UnansweredEvents(engine));
    }

    [Fact]
    public void HeldPushback_IsFlaggedByItsAgeFromWhenItWasHeard()
    {
        (SimulationEngine engine, AiPositionConfig ground) = Loaded(JetOnS7);
        AircraftState aircraft = Aircraft(engine, AiTestFixture.Callsign);
        AirportGroundLayout layout = engine.ResolveGroundLayout(aircraft)!;
        LatLon ahead = GeoMath.ProjectPoint(aircraft.Position, aircraft.TrueHeading, 0.1);
        AircraftState blocker = HoldingOnTheTaxiway(engine, layout, "N9BLK", aircraft.Position, ahead);
        Block(engine, aircraft, 100);
        PilotPendingRequest request = Call(aircraft, PilotPendingRequestKind.Pushback, 0);
        double heardAt = DrainUntilHeard(engine, request, 0);
        var probe = new RuleProbe(engine, ground);
        var rule = new PushOffStandRule();

        double agedFromTheAsk = PushOffStandRule.PushbackHeldAgeSeconds + 20;
        Assert.True(agedFromTheAsk + 1 - heardAt < PushOffStandRule.PushbackHeldAgeSeconds);
        AssertStandsBy(rule, probe, [aircraft, blocker], agedFromTheAsk);
        Assert.False(Held(engine, ground), "flagged by its age from the ask");

        DispatchStandby(engine, probe);
        double agedFromHeard = Math.Ceiling(heardAt) + PushOffStandRule.PushbackHeldAgeSeconds;
        ReAsk(aircraft, agedFromHeard);
        AssertStandsBy(rule, probe, [aircraft, blocker], agedFromHeard);
        Assert.True(Held(engine, ground), "not flagged by its age from when it was heard");
    }

    [Fact]
    public void RequestWithNoQueuedLine_CountsFromWhenItWasMade()
    {
        (SimulationEngine engine, AiPositionConfig ground) = Loaded(AiTestFixture.ParkedAtOak);
        AircraftState aircraft = Aircraft(engine, AiTestFixture.Callsign);
        PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.Taxi,
            5,
            PilotResponder.BuildReadyToTaxi(aircraft, Facility, "A"),
            PilotRequestContext.Facility(Facility)
        );
        var rule = new AnswerTaxiOutRule();

        (double at, AiCommandRequest answer) = FirstAnswer(engine, new RuleProbe(engine, ground), rule, aircraft, 5);

        Assert.Equal(Math.Ceiling(5 + AiPacing.ThinkTimeSeconds(aircraft.Callsign, rule.Name)), at);
        Assert.StartsWith("TAXI ", answer.Canonical, StringComparison.Ordinal);
    }

    /// <summary>
    /// A call queued at second 0 behind a fifty-second transmission, the rule run every second: its first command is
    /// <paramref name="answer"/>, on the first second its think time from the end of the call's airing is over.
    /// </summary>
    private void AssertAnsweredAThinkTimeAfterItsAiring(string scenario, PilotPendingRequestKind kind, IDecisionRule rule, string answer)
    {
        (SimulationEngine engine, AiPositionConfig ground) = Loaded(scenario);
        AircraftState aircraft = Aircraft(engine, AiTestFixture.Callsign);
        Block(engine, aircraft, 50);
        PilotPendingRequest request = Call(aircraft, kind, 0);

        (double at, AiCommandRequest issued) = FirstAnswer(engine, new RuleProbe(engine, ground), rule, aircraft, 0);

        Assert.True(request.HeardAtSeconds is not null, $"{issued.Canonical} at {at} s, before the call was on the air");
        double heardAt = request.HeardAtSeconds.Value;
        Assert.True(heardAt > 50, $"heard at {heardAt} s");
        Assert.Equal(Math.Ceiling(heardAt + AiPacing.ThinkTimeSeconds(aircraft.Callsign, rule.Name)), at);
        Assert.StartsWith(answer, issued.Canonical, StringComparison.Ordinal);
    }

    /// <summary>Drains the frequency and runs the rule every second from <paramref name="from"/>; returns its first command and when.</summary>
    private static (double At, AiCommandRequest Issued) FirstAnswer(
        SimulationEngine engine,
        RuleProbe probe,
        IDecisionRule rule,
        AircraftState aircraft,
        int from
    )
    {
        for (int now = from; now < from + 120; now++)
        {
            Drain(engine, now);
            rule.Evaluate(probe.Scope([aircraft], now));
            if (probe.Sink.Issued.Count > 0)
            {
                return (now, Assert.Single(probe.Sink.Issued));
            }
        }

        throw new InvalidOperationException($"{rule.Name} issued nothing for {aircraft.Callsign} in 120 s");
    }

    /// <summary>The rule, run at <paramref name="now"/> and a second later, says one standby.</summary>
    private static void AssertStandsBy(PushOffStandRule rule, RuleProbe probe, List<AircraftState> world, double now)
    {
        int before = probe.Sink.Issued.Count;
        rule.Evaluate(probe.Scope(world, now));
        rule.Evaluate(probe.Scope(world, now + 1));
        Assert.True(IsStandby(Assert.Single(probe.Sink.Issued.Skip(before)).Canonical));
    }

    private static string JetOnS7 { get; } =
        AiTestFixture
            .ParkedAtOak.Replace("\"C172\"", "\"B738\"", StringComparison.Ordinal)
            .Replace("\"cruiseSpeed\": 100", "\"cruiseSpeed\": 430", StringComparison.Ordinal)
            .Replace("\"parking\": \"SIG1\"", "\"parking\": \"S7\"", StringComparison.Ordinal);

    private const string TwoParked = """
        {
          "id": "heard-request",
          "name": "Heard request",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "SIG1" },
              "flightplan": { "rules": "VFR", "departure": "KOAK", "destination": "KOAK",
                "cruiseAltitude": 1500, "cruiseSpeed": 100, "route": "", "remarks": "", "aircraftType": "C172" }
            },
            {
              "id": "a2",
              "aircraftId": "N738SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "GA16" },
              "flightplan": { "rules": "VFR", "departure": "KOAK", "destination": "KOAK",
                "cruiseAltitude": 1500, "cruiseSpeed": 100, "route": "", "remarks": "", "aircraftType": "C172" }
            }
          ]
        }
        """;

    private (SimulationEngine Engine, AiPositionConfig Ground) Loaded(string scenario)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        return (AiTestFixture.Load(scenario, _zoa, 7, [ground]), ground);
    }

    private static AircraftState Aircraft(SimulationEngine engine, string callsign) =>
        engine.FindAircraft(callsign) ?? throw new InvalidOperationException($"{callsign} is not in the world");

    /// <summary>Queues the pilot's line and records the request it voices, as every calling site does.</summary>
    private static PilotPendingRequest Call(AircraftState aircraft, PilotPendingRequestKind kind, double now)
    {
        PilotSpeechText line =
            (kind == PilotPendingRequestKind.Pushback)
                ? PilotResponder.BuildPushbackRequest(aircraft, Facility, "A", ReadyToTaxiLocation.ForStandCall(aircraft))
                : PilotResponder.BuildReadyToTaxi(aircraft, Facility, "A");
        PilotResponder.QueueSoloPilotTransmission(aircraft, line, PilotTransmissionKind.Proactive, initialContact: false);
        return PilotRequestTracker.RecordRequest(aircraft, kind, now, line, PilotRequestContext.Facility(Facility));
    }

    /// <summary>A taxi request made at second 0 with no line queued for it, so no airing is ever recorded.</summary>
    private static PilotPendingRequest RecordUnqueued(AircraftState aircraft) =>
        PilotRequestTracker.RecordRequest(
            aircraft,
            PilotPendingRequestKind.Taxi,
            0,
            PilotResponder.BuildReadyToTaxi(aircraft, Facility, "A"),
            PilotRequestContext.Facility(Facility)
        );

    private static int CollisionSeed(IReadOnlyList<PilotTransmission> lines, double at, AircraftState aircraft)
    {
        var collisions = new RadioCollisionSettings(true, SimulationWorld.FrequencyKeyFor(aircraft.TunedPosition));
        for (int seed = 0; seed <= 999; seed++)
        {
            var replica = new FrequencyState();
            foreach (PilotTransmission line in lines)
            {
                replica.Enqueue(line);
            }

            if (replica.DequeueReady(at, seed, collisions).Count == 2)
            {
                return seed;
            }
        }

        throw new InvalidOperationException("No seed from 0 to 999 makes the two calls collide.");
    }

    private static void ReAsk(AircraftState aircraft, double now) =>
        Assert.True(PilotRequestTracker.TryQueueFollowUp(aircraft, now, studentPosition: null, _ => null));

    private static void Drain(SimulationEngine engine, double now) =>
        engine.World.DrainReadyPilotTransmissions(now, 7, studentPosition: null, radioCollisions: false);

    /// <summary>Drains the frequency every second from <paramref name="from"/> until the call has aired; returns when it was heard.</summary>
    private static double DrainUntilHeard(SimulationEngine engine, PilotPendingRequest request, int from)
    {
        for (int now = from; request.AwaitingAir && (now < from + 300); now++)
        {
            Drain(engine, now);
        }

        return request.HeardAtSeconds ?? throw new InvalidOperationException("The call never went on the air");
    }

    /// <summary>Puts a line of <paramref name="seconds"/> that arms no gate at the head of the aircraft's frequency.</summary>
    private static void Block(SimulationEngine engine, AircraftState aircraft, int seconds)
    {
        string words = string.Join(' ', Enumerable.Repeat("roger", seconds * 4));
        double airtime = FrequencyState.EstimateAirtimeSeconds(words);
        Assert.Equal(seconds, airtime);
        engine
            .World.FrequencyFor(aircraft)
            .Enqueue(new PilotTransmission("N999ZZ", words, words, PilotResponder.SourceResponse, PilotTransmissionKind.Readback, airtime));
    }

    private static bool Unanswered(SimulationEngine engine, AiPositionConfig ground) =>
        engine.Scenario!.AiAnomalies.IsOpen(AiAnomalyKind.UnansweredPilotRequest, ground.PositionId, AiTestFixture.Callsign);

    private static List<AiAnomalyEvent> UnansweredEvents(SimulationEngine engine) =>
        [.. engine.Scenario!.AiAnomalies.Drain().Where(e => e.Kind == AiAnomalyKind.UnansweredPilotRequest)];

    private static bool Held(SimulationEngine engine, AiPositionConfig ground) =>
        engine.Scenario!.AiAnomalies.IsOpen(AiAnomalyKind.PushbackHeld, ground.PositionId, AiTestFixture.Callsign);
}
