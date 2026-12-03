using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

public sealed class M104PendingRequestTests
{
    [Fact]
    public void RecordRequest_SchedulesNormalFollowUp()
    {
        AircraftState ac = NewAircraft();

        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Taxi, nowSeconds: 10, ReadyToTaxiLine, PilotRequestContext.None);

        Assert.NotNull(ac.PendingPilotRequest);
        Assert.Equal(PilotPendingRequestKind.Taxi, ac.PendingPilotRequest.Kind);
        Assert.Equal(PilotPendingRequestResponseState.None, ac.PendingPilotRequest.ResponseState);
        Assert.Equal(10, ac.PendingPilotRequest.FirstRequestedAtSeconds);
        Assert.Equal(10, ac.PendingPilotRequest.LastRequestedAtSeconds);
        Assert.Equal(130, ac.PendingPilotRequest.NextFollowUpDueSeconds);
    }

    [Fact]
    public void TickPendingRequests_QueuesFollowUpAtDueTime()
    {
        AircraftState ac = NewAircraft();
        ac.IsOnGround = true;
        SimScenarioState scenario = NewScenario(elapsedSeconds: 129);
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Taxi, nowSeconds: 10, ReadyToTaxiLine, PilotRequestContext.None);

        PilotProactive.TickPendingRequests(ac, scenario, _ => null);
        Assert.Empty(ac.PendingPilotTransmissions);

        scenario.ElapsedSeconds = 130;
        PilotProactive.TickPendingRequests(ac, scenario, _ => null);

        PilotTransmission transmission = Assert.Single(ac.PendingPilotTransmissions);
        // Re-queued follow-up: terminal (SAY) form is the callsign-free stored form (SAY column carries the callsign).
        Assert.Equal("ground, ready to taxi.", transmission.Text);
        Assert.Equal(130, ac.PendingPilotRequest!.LastRequestedAtSeconds);
        Assert.Equal(250, ac.PendingPilotRequest.NextFollowUpDueSeconds);
    }

    [Theory]
    [InlineData("STBY")]
    [InlineData("ROGER")]
    public void SendCommand_AcknowledgementMovesPendingRequestToStandby(string command)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped()) { Scenario = NewScenario(elapsedSeconds: 20) };
        AircraftState ac = NewAircraft();
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Taxi, nowSeconds: 10, ReadyToTaxiLine, PilotRequestContext.None);
        engine.World.AddAircraft(ac);

        CommandResult result = engine.SendCommand(ac.Callsign, command);

        Assert.True(result.Success, result.Message);
        Assert.Equal(PilotPendingRequestResponseState.Standby, ac.PendingPilotRequest!.ResponseState);
        // The 150 s re-ask delay after a standby, from the acknowledgement at 20 s.
        Assert.Equal(170, ac.PendingPilotRequest.NextFollowUpDueSeconds);
        Assert.True(ac.HasControllerAcknowledgedInitialContact);
        Assert.Empty(ac.PendingPilotTransmissions);
    }

    [Fact]
    public void SendCommand_TaxiClosesPendingTaxiRequest()
    {
        AircraftState ac = NewAircraft();
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Taxi, nowSeconds: 10, ReadyToTaxiLine, PilotRequestContext.None);
        var compound = new CompoundCommand([new ParsedBlock(null, [new TaxiCommand(["A"], [], Expedite: false, DestinationRunway: "28R")])]);

        PilotRequestTracker.ApplyControllerResponse(ac, compound, nowSeconds: 20);

        Assert.Equal(PilotPendingRequestResponseState.Satisfied, ac.PendingPilotRequest!.ResponseState);
    }

    /// <summary>A push past a point answers a pending pushback request as a PUSH does.</summary>
    [Fact]
    public void PushpSatisfiesPushbackRequest()
    {
        AircraftState ac = NewAircraft();
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Pushback, nowSeconds: 10, ReadyToTaxiLine, PilotRequestContext.None);
        PushbackPastCommand pushp = Assert.IsType<PushbackPastCommand>(CommandParser.Parse("PUSHP A G N").Value);
        var compound = new CompoundCommand([new ParsedBlock(null, [pushp])]);

        PilotRequestTracker.ApplyControllerResponse(ac, compound, nowSeconds: 20);

        Assert.Equal(PilotPendingRequestResponseState.Satisfied, ac.PendingPilotRequest!.ResponseState);
    }

    // YAAT-308: FOLLOWG takes the aircraft off its stand (AtParkingPhase.CanAcceptCommand clears the phase),
    // so the ready-to-taxi request it answers is satisfied — otherwise a taxiing aircraft re-announced
    // "at parking … ready to taxi" every 120 s.
    [Fact]
    public void FollowGroundSatisfiesTaxiRequest()
    {
        AircraftState ac = NewAircraft();
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Taxi, nowSeconds: 10, ReadyToTaxiLine, PilotRequestContext.None);
        var compound = new CompoundCommand([new ParsedBlock(null, [new FollowGroundCommand("N999ZZ")])]);

        PilotRequestTracker.ApplyControllerResponse(ac, compound, nowSeconds: 20);

        Assert.Equal(PilotPendingRequestResponseState.Satisfied, ac.PendingPilotRequest!.ResponseState);
    }

    // YAAT-308: a ready-to-taxi follow-up is only voiced while the aircraft is stopped and waiting. An
    // aircraft that has started taxiing must not re-announce the request.
    [Fact]
    public void TaxiFollowUp_NotRevoicedWhenAircraftNotAtParking()
    {
        AircraftState ac = NewAircraft();
        ac.IsOnGround = true;
        var phases = new PhaseList();
        phases.Add(new TaxiingPhase());
        phases.Start(MinimalPhaseContext(ac));
        ac.Phases = phases;
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Taxi, nowSeconds: 10, ReadyToTaxiLine, PilotRequestContext.None);

        Assert.False(PilotRequestTracker.TryQueueFollowUp(ac, nowSeconds: 130, studentPosition: null, airportLookup: _ => null));

        Assert.Equal(PilotPendingRequestResponseState.Superseded, ac.PendingPilotRequest!.ResponseState);
        Assert.Empty(ac.PendingPilotTransmissions);
    }

    // A VFR pattern aircraft transmits "request closed traffic" (recorded by PatternEntryPhase as a
    // Landing request). Per 7110.65 3-10-11 the controller grants it with "LEFT/RIGHT CLOSED TRAFFIC
    // APPROVED" — YAAT's MLT/MRT. That grant must satisfy the request; otherwise the pilot re-announces
    // "request closed traffic" every 120 s (the issue #307 class). The AirspaceEntry arm already treats
    // MLT/MRT as satisfying, so the Landing arm omitting them is an asymmetry.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MakeTraffic_ClosesPendingClosedTrafficLandingRequest(bool left)
    {
        AircraftState ac = NewAircraft();
        ac.IsOnGround = false;
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Landing, nowSeconds: 10, ClosedTrafficLine, PilotRequestContext.None);
        ParsedCommand makeTraffic = left ? new MakeLeftTrafficCommand(null, null) : new MakeRightTrafficCommand(null, null);
        var compound = new CompoundCommand([new ParsedBlock(null, [makeTraffic])]);

        PilotRequestTracker.ApplyControllerResponse(ac, compound, nowSeconds: 20);

        Assert.Equal(PilotPendingRequestResponseState.Satisfied, ac.PendingPilotRequest!.ResponseState);
    }

    [Fact]
    public void ClearedForTakeoff_ClosesPendingTakeoffRequest()
    {
        AircraftState ac = NewAircraft();
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Takeoff, nowSeconds: 10, ReadyForDepartureLine, PilotRequestContext.None);
        var compound = new CompoundCommand([new ParsedBlock(null, [new ClearedForTakeoffCommand(new DefaultDeparture())])]);

        PilotRequestTracker.ApplyControllerResponse(ac, compound, nowSeconds: 20);

        Assert.Equal(PilotPendingRequestResponseState.Satisfied, ac.PendingPilotRequest!.ResponseState);
    }

    // Issue #307: whatever left a ground-only request open, an airborne aircraft must never re-announce
    // it — "holding short runway 28R, ready for departure" from 3000 ft was the reported symptom.
    [Theory]
    [InlineData(PilotPendingRequestKind.Taxi)]
    [InlineData(PilotPendingRequestKind.Takeoff)]
    public void TryQueueFollowUp_AirborneAircraftClosesGroundOnlyRequest(PilotPendingRequestKind kind)
    {
        AircraftState ac = NewAircraft();
        ac.IsOnGround = false;
        PilotRequestTracker.RecordRequest(ac, kind, nowSeconds: 10, ReadyForDepartureLine, PilotRequestContext.None);

        Assert.False(PilotRequestTracker.TryQueueFollowUp(ac, nowSeconds: 130, studentPosition: null, airportLookup: _ => null));

        Assert.Equal(PilotPendingRequestResponseState.Superseded, ac.PendingPilotRequest!.ResponseState);
        Assert.Empty(ac.PendingPilotTransmissions);
    }

    [Fact]
    public void TryQueueFollowUp_OnGroundAircraftStillFollowsUp()
    {
        AircraftState ac = NewAircraft();
        ac.IsOnGround = true;
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Takeoff, nowSeconds: 10, ReadyForDepartureLine, PilotRequestContext.None);

        Assert.True(PilotRequestTracker.TryQueueFollowUp(ac, nowSeconds: 130, studentPosition: null, airportLookup: _ => null));

        Assert.Single(ac.PendingPilotTransmissions);
    }

    // An airborne-only request kind is untouched by the ground-only guard.
    [Fact]
    public void TryQueueFollowUp_AirborneApproachRequestStillFollowsUp()
    {
        AircraftState ac = NewAircraft();
        ac.IsOnGround = false;
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Approach, nowSeconds: 10, ReadyForDepartureLine, PilotRequestContext.None);

        Assert.True(PilotRequestTracker.TryQueueFollowUp(ac, nowSeconds: 130, studentPosition: null, airportLookup: _ => null));

        Assert.Single(ac.PendingPilotTransmissions);
    }

    // The two-re-ask cap is for requests for lower and approach only; a ready-to-taxi request keeps re-asking
    // every 120 s.
    [Fact]
    public void TryQueueFollowUp_UnansweredTaxiRequest_ReasksPastTwoAtEvery120s()
    {
        AircraftState ac = NewAircraft();
        ac.IsOnGround = true;
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Taxi, nowSeconds: 10, ReadyToTaxiLine, PilotRequestContext.None);

        foreach (double now in new[] { 130.0, 250.0, 370.0, 490.0 })
        {
            Assert.True(PilotRequestTracker.TryQueueFollowUp(ac, now, studentPosition: null, airportLookup: _ => null), $"No re-ask at {now}");
            Assert.Single(ac.PendingPilotTransmissions);
            ac.PendingPilotTransmissions.Clear();
            Assert.Equal(now + 120, ac.PendingPilotRequest!.NextFollowUpDueSeconds);
        }

        Assert.Equal(4, ac.PendingPilotRequest!.FollowUpsVoiced);
    }

    [Fact]
    public void TryQueueFollowUp_UnansweredApproachRequest_StopsAfterTwoReasks()
    {
        AircraftState ac = NewAircraft();
        ac.IsOnGround = false;
        PilotRequestTracker.RecordRequest(ac, PilotPendingRequestKind.Approach, nowSeconds: 10, ReadyForDepartureLine, PilotRequestContext.None);

        Assert.True(PilotRequestTracker.TryQueueFollowUp(ac, nowSeconds: 130, studentPosition: null, airportLookup: _ => null));
        ac.PendingPilotTransmissions.Clear();
        Assert.True(PilotRequestTracker.TryQueueFollowUp(ac, nowSeconds: 250, studentPosition: null, airportLookup: _ => null));
        ac.PendingPilotTransmissions.Clear();
        Assert.False(PilotRequestTracker.TryQueueFollowUp(ac, nowSeconds: 370, studentPosition: null, airportLookup: _ => null));

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.Equal(PilotRequestTracker.MaxFollowUps, ac.PendingPilotRequest!.FollowUpsVoiced);
        Assert.True(ac.PendingPilotRequest.IsOpen);
    }

    [Fact]
    public void AtParking_InitialCallupRecordsTaxiRequest()
    {
        AircraftState ac = NewAircraft();
        ac.IsOnGround = true;
        ac.Ground = new AircraftGroundOps { ParkingSpot = "KILO RAMP", InitialCallup = InitialCallupPlan.StandCall };
        var phase = new AtParkingPhase();
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 1,
            Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
            SoloTrainingMode = true,
            ScenarioElapsedSeconds = 5,
            ScenarioId = "TEST-SCENARIO",
            SoloParkingInitialCallupRatePercent = 100,
        };

        phase.OnStart(ctx);
        phase.ElapsedSeconds = 5;
        phase.OnTick(ctx);

        Assert.Single(ac.PendingPilotTransmissions);
        Assert.NotNull(ac.PendingPilotRequest);
        Assert.Equal(PilotPendingRequestKind.Taxi, ac.PendingPilotRequest.Kind);
        Assert.Equal(125, ac.PendingPilotRequest.NextFollowUpDueSeconds);
    }

    // Terminal (SAY, callsign-free) + spoken (TTS, callsign spelled) forms of a ready-to-taxi call,
    // mirroring what the six proactive builders produce.
    private static readonly PilotSpeechText ReadyToTaxiLine = new(
        "ground, ready to taxi.",
        "ground, november one two three alpha bravo, ready to taxi."
    );

    private static readonly PilotSpeechText ClosedTrafficLine = new(
        "tower, three miles south at one thousand five hundred, request closed traffic.",
        "tower, november one two three alpha bravo, three miles south at one thousand five hundred, request closed traffic."
    );

    private static readonly PilotSpeechText ReadyForDepartureLine = new(
        "tower, holding short runway 28R, ready for departure.",
        "tower, november one two three alpha bravo holding short runway two eight right, ready for departure."
    );

    private static AircraftState NewAircraft() =>
        new()
        {
            Callsign = "N123AB",
            AircraftType = "C172",
            Position = new LatLon(37.0, -122.0),
            TrueHeading = new TrueHeading(270),
            TrueTrack = new TrueHeading(270),
            FlightPlan = new AircraftFlightPlan { FlightRules = "VFR", HasFlightPlan = true },
        };

    private static SimScenarioState NewScenario(double elapsedSeconds) =>
        new()
        {
            ScenarioId = "test",
            ScenarioName = "Test",
            RngSeed = 1,
            OriginalScenarioJson = "{}",
            SoloTrainingMode = true,
            ElapsedSeconds = elapsedSeconds,
        };

    private static PhaseContext MinimalPhaseContext(AircraftState ac) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 1,
            Logger = Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance,
        };
}
