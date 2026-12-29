using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// The monitoring mark a MON sets (<see cref="AircraftState.MonitoringUntilAddressed"/>): the four ground calls it withholds
/// (ready for departure at the hold line, the lined-up call, the arrival's taxi-in request, the initial call-up), each made
/// as usual once a CT has cleared the mark; the instruction from the monitored position that clears it, whose read-back is
/// heard; the request recorded without a word for an AI-staffed position, which the AI still serves; the clearance request
/// a pilot monitoring an AI Ground still makes aloud to the delivery student; and the one unprompted call after three minutes
/// unaddressed.
/// </summary>
public class MonitorSilenceTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public MonitorSilenceTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private ArtccConfigRoot Zoa
    {
        get
        {
            Assert.SkipWhen(_zoa is null, "ZOA config not available");
            return _zoa!;
        }
    }

    private TrackOwner Position(string callsign) => Zoa.ResolvePosition(Zoa.FindPositionByCallsign(callsign, null)!.Id)!;

    private static AircraftState MakeAircraft(bool isVfr = false, string? parkingSpot = null) =>
        new()
        {
            Callsign = "TEST1",
            AircraftType = "B738",
            Position = new LatLon(37.0, -122.0),
            TrueHeading = new TrueHeading(280),
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { FlightRules = isVfr ? "VFR" : "IFR", HasFlightPlan = !isVfr },
            Ground = new AircraftGroundOps { ParkingSpot = parkingSpot, InitialCallup = InitialCallupPlan.StandCall },
            Phases = new PhaseList(),
        };

    private static PhaseContext Ctx(AircraftState ac, RunwayInfo? rwy = null, double nowSeconds = 0) =>
        new()
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = ac,
            Targets = ac.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 1.0,
            Runway = rwy,
            FieldElevation = rwy?.ElevationFt ?? 0,
            Logger = NullLogger.Instance,
            SoloTrainingMode = true,
            ScenarioId = "TEST-SCENARIO",
            ScenarioElapsedSeconds = nowSeconds,
            SoloParkingInitialCallupRatePercent = 100,
            InitialContactTransfers = InitialContactTransferCatalog.Empty,
        };

    private static void TickAt(Phase phase, PhaseContext ctx, double phaseElapsedSeconds)
    {
        phase.ElapsedSeconds = phaseElapsedSeconds;
        phase.OnTick(ctx);
    }

    /// <summary>A student CT to the monitored tower: the transfer that clears the mark, its read-back dropped from the queue.</summary>
    private void ClearByContact(AircraftState ac)
    {
        DispatchContext ctx = TestDispatch.Context(new Random(0), soloTrainingMode: true, artccConfig: Zoa);
        Assert.True(ContactCommandHandler.HandleContact(new ContactCommand("OAK_TWR"), ac, ctx).Success);
        Assert.Null(ac.MonitoringUntilAddressed);
        ac.PendingPilotTransmissions.Clear();
    }

    private static HoldingShortPhase HoldShortOf28R() =>
        new(
            new HoldShortPoint
            {
                NodeId = 1,
                Reason = HoldShortReason.DestinationRunway,
                TargetName = "28R",
            },
            HoldShortArrival.HeldShort
        );

    // --- Hold line: ready for departure ---

    [Fact]
    public void HoldLine_AfterMonitor_MakesNoReadyCall()
    {
        AircraftState ac = MakeAircraft();
        ac.StartMonitoring(Position("OAK_TWR"));

        HoldShortOf28R().OnStart(Ctx(ac));

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.Null(ac.PendingPilotRequest);
    }

    [Fact]
    public void HoldLine_AfterContact_MakesTheReadyCall()
    {
        AircraftState ac = MakeAircraft();
        ac.StartMonitoring(Position("OAK_TWR"));
        ClearByContact(ac);

        HoldShortOf28R().OnStart(Ctx(ac));

        Assert.Contains("ready for departure", Assert.Single(ac.PendingPilotTransmissions).SpeechText);
        Assert.Equal(PilotPendingRequestKind.Takeoff, ac.PendingPilotRequest?.Kind);
    }

    [Fact]
    public void ReactionDelayedContact_AtTheHoldLine_MakesNoReadyCall()
    {
        AircraftState ac = MakeAircraft();
        ac.TunedPosition = TrackOwner.Elsewhere;
        var contact = new CompoundCommand([new ParsedBlock(null, [new ContactCommand("NCT_4U")])]);
        SimulationEngine.DeferForReaction(ac, contact, seconds: 5, DispatchOrigin.Human, facilityHint: null);
        Assert.Single(ac.DeferredDispatches).MarkedToldToLeave = true;

        HoldShortOf28R().OnStart(Ctx(ac));

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.Null(ac.PendingPilotRequest);
        Assert.Same(TrackOwner.Elsewhere, ac.TunedPosition);
    }

    [Fact]
    public void HoldLine_LeftUnaddressedThreeMinutes_MakesOneReadyCall()
    {
        AircraftState ac = MakeAircraft();
        ac.StartMonitoring(Position("OAK_TWR"));
        HoldingShortPhase phase = HoldShortOf28R();

        phase.OnStart(Ctx(ac, nowSeconds: 100));
        TickAt(phase, Ctx(ac, nowSeconds: 279), 179);
        Assert.Empty(ac.PendingPilotTransmissions);

        TickAt(phase, Ctx(ac, nowSeconds: 280), 180);
        string call = Assert.Single(ac.PendingPilotTransmissions).SpeechText;
        Assert.Contains("holding short runway two eight right", call, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ready for departure", call);
        Assert.Equal(PilotPendingRequestKind.Takeoff, ac.PendingPilotRequest?.Kind);

        TickAt(phase, Ctx(ac, nowSeconds: 281), 181);
        TickAt(phase, Ctx(ac, nowSeconds: 700), 600);
        Assert.Single(ac.PendingPilotTransmissions);
        Assert.NotNull(ac.MonitoringUntilAddressed);
    }

    [Fact]
    public void OpenRequest_GetsNoFollowUpWhileMonitoring()
    {
        AircraftState ac = MakeAircraft();
        ac.StartMonitoring(Position("OAK_TWR"));
        HoldingShortPhase phase = HoldShortOf28R();
        phase.OnStart(Ctx(ac, nowSeconds: 0));
        TickAt(phase, Ctx(ac, nowSeconds: 180), 180);
        ac.PendingPilotTransmissions.Clear();

        bool voiced = PilotRequestTracker.TryQueueFollowUp(ac, 2000, null, _ => null);

        Assert.False(voiced);
        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.True(ac.PendingPilotRequest!.IsOpen);
    }

    // --- Lined up and waiting ---

    [Fact]
    public void LinedUp_AfterMonitor_MakesNoCall()
    {
        AircraftState ac = MakeAircraft();
        ac.StartMonitoring(Position("OAK_TWR"));
        RunwayInfo rwy = TestRunwayFactory.Make(designator: "28R");
        var phase = new LinedUpAndWaitingPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);
        TickAt(phase, ctx, 90);
        TickAt(phase, Ctx(ac, rwy, 600), 600);

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.False(ac.HasAnnouncedLinedUpReady);
    }

    [Fact]
    public void LinedUp_AfterContact_MakesTheCall()
    {
        AircraftState ac = MakeAircraft();
        ac.StartMonitoring(Position("OAK_TWR"));
        ClearByContact(ac);
        RunwayInfo rwy = TestRunwayFactory.Make(designator: "28R");
        var phase = new LinedUpAndWaitingPhase();
        PhaseContext ctx = Ctx(ac, rwy);

        phase.OnStart(ctx);
        TickAt(phase, ctx, 90);

        Assert.Contains("runway two eight right, ready", Assert.Single(ac.PendingPilotTransmissions).SpeechText, StringComparison.OrdinalIgnoreCase);
        Assert.True(ac.HasAnnouncedLinedUpReady);
    }

    // --- Initial call-up from the stand ---

    [Fact]
    public void InitialCallup_AfterMonitor_MakesNoCall()
    {
        AircraftState ac = MakeAircraft(isVfr: true, parkingSpot: "KILO RAMP");
        ac.StartMonitoring(Position("OAK_GND"));
        var phase = new AtParkingPhase();
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);
        TickAt(phase, ctx, 5);
        TickAt(phase, Ctx(ac, nowSeconds: 600), 600);

        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.Null(ac.PendingPilotRequest);
        Assert.False(ac.Ground.InitialCallupDecisionProcessed);
    }

    [Fact]
    public void InitialCallup_AfterContact_MakesTheCall()
    {
        AircraftState ac = MakeAircraft(isVfr: true, parkingSpot: "KILO RAMP");
        ac.StartMonitoring(Position("OAK_GND"));
        ClearByContact(ac);
        var phase = new AtParkingPhase();
        PhaseContext ctx = Ctx(ac);

        phase.OnStart(ctx);
        TickAt(phase, ctx, 5);

        Assert.Contains("at kilo ramp", Assert.Single(ac.PendingPilotTransmissions).SpeechText, StringComparison.OrdinalIgnoreCase);
        Assert.True(ac.Ground.InitialCallupDecisionProcessed);
    }

    // --- Arrival taxi-in request (engine) ---

    /// <summary>OAK, the student on Ground, an AI Local of its own; the arrival lands and exits.</summary>
    private (SimulationEngine Engine, AiPositionConfig Tower, AircraftState Aircraft) GroundStudentLanded()
    {
        AiPositionConfig tower = TestAiPositions.OakTower(Zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, Zoa, 7, [tower]);
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = Position("OAK_GND");
        scenario.StudentPositionType = "GND";
        Assert.True(engine.DispatchAiCommand(tower, AiTestFixture.Callsign, "CLAND").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingAfterExitPhase, 400);
        return (engine, tower, aircraft);
    }

    private static bool HasTaxiInRequest(AircraftState ac) =>
        ac.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi, TaxiIn: true };

    [Fact]
    public void TaxiIn_AfterMonitorGround_IsWithheld_ThenMadeOnceAfterThreeMinutes()
    {
        (SimulationEngine engine, AiPositionConfig tower, AircraftState aircraft) = GroundStudentLanded();
        Assert.True(engine.DispatchAiCommand(tower, AiTestFixture.Callsign, "MON OAK_GND").Success);
        Assert.True(aircraft.Ground.ReleasedToGround);

        AiTestFixture.Tick(engine, 30);
        Assert.False(HasTaxiInRequest(aircraft));
        Assert.True(aircraft.Ground.AwaitingTaxiInCall);
        double withheldAt = aircraft.MonitorWithheldCallAtSeconds!.Value;

        aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, HasTaxiInRequest, 200);
        PilotPendingRequest request = aircraft.PendingPilotRequest!;
        Assert.True(request.FirstRequestedAtSeconds >= withheldAt + MonitoringCall.UnpromptedCallDelaySeconds);
        Assert.Contains("clear of runway", request.LastPilotLine);

        AiTestFixture.Tick(engine, (int)PilotRequestTracker.NormalFollowUpDelaySeconds + 30);
        Assert.Equal(0, aircraft.PendingPilotRequest!.FollowUpsVoiced);
        Assert.Equal(request.LastRequestedAtSeconds, aircraft.PendingPilotRequest.LastRequestedAtSeconds);
    }

    [Fact]
    public void TaxiIn_AfterContactGround_IsMade()
    {
        (SimulationEngine engine, AiPositionConfig tower, AircraftState aircraft) = GroundStudentLanded();
        Assert.True(engine.DispatchAiCommand(tower, AiTestFixture.Callsign, "CT OAK_GND").Success);

        aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, HasTaxiInRequest, 10);

        Assert.Null(aircraft.MonitoringUntilAddressed);
    }

    // --- What clears the mark (engine) ---

    /// <summary>OAK, the student on Local, an AI Ground (observer) that taxis the parked aircraft to 28R and hands it over with MON.</summary>
    private (SimulationEngine Engine, AiPositionConfig Ground, AircraftState Aircraft) MonitoredAtTheHoldLine()
    {
        AiPositionConfig ground = TestAiPositions.OakGround(Zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, Zoa, 7, [ground]);
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = Position("OAK_TWR");
        scenario.StudentPositionType = "TWR";
        scenario.CommandRunDelayMinSeconds = 0;
        scenario.CommandRunDelayMaxSeconds = 0;
        Assert.True(engine.DispatchAiCommand(ground, AiTestFixture.Callsign, "TAXIAUTO 28R").Success);
        Assert.True(engine.DispatchAiCommand(ground, AiTestFixture.Callsign, "MON OAK_TWR").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingShortPhase, 900);
        Assert.Equal(Position("OAK_TWR"), aircraft.MonitoringUntilAddressed);
        Assert.Null(aircraft.TunedPosition);
        Assert.False(aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Takeoff });
        return (engine, ground, aircraft);
    }

    [Fact]
    public void InstructionFromTheMonitoredPosition_ClearsTheMark_AndItsReadbackIsHeard()
    {
        (SimulationEngine engine, _, AircraftState aircraft) = MonitoredAtTheHoldLine();
        aircraft.PendingPilotTransmissions.Clear();

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "LUAW").Success);

        Assert.Null(aircraft.MonitoringUntilAddressed);
        Assert.Contains(aircraft.PendingPilotTransmissions, t => t.SpeechText.Contains("line up and wait", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void InstructionFromAnotherPosition_LeavesTheMark()
    {
        (SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft) = MonitoredAtTheHoldLine();

        engine.DispatchAiCommand(ground, AiTestFixture.Callsign, "SQ 4321");

        Assert.Equal(Position("OAK_TWR"), aircraft.MonitoringUntilAddressed);
    }

    // --- AI-staffed monitored Ground ---

    [Fact]
    public void MonitorToAnAiGround_RecordsTheTaxiInRequestSilently_AndTheAiServesIt()
    {
        AiPositionConfig ground = TestAiPositions.OakGround(Zoa);
        SimulationEngine engine = AiTestFixture.LoadWith(AiTestFixture.OnFinalAtOak, Zoa, 7, [ground], null, p => new GroundBrain(p));
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = Position("OAK_TWR");
        scenario.StudentPositionType = "TWR";
        var heard = new List<string>();
        engine.PilotSpeechEmitted += (callsign, text) =>
        {
            if (callsign == AiTestFixture.Callsign)
            {
                heard.Add(text.Terminal);
            }
        };
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CLAND").Success);
        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingAfterExitPhase, 400);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "MON OAK_GND").Success);
        heard.Clear();

        AircraftState aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, HasTaxiInRequest, 10);
        Assert.DoesNotContain(heard, line => line.Contains("clear of runway", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(aircraft.PendingPilotTransmissions, t => t.SpeechText.Contains("clear of runway", StringComparison.OrdinalIgnoreCase));

        string stand = aircraft.PendingPilotRequest!.ParkingName!;
        string aiId = AiConnectionId.Format(ground.PositionId);
        aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            _ =>
                scenario.ActionLog.OfType<RecordedCommand>().Any(a => (a.ConnectionId == aiId) && GroundRuleHarness.IsTaxiTo(a.Command, $"@{stand}")),
            120
        );
        Assert.Null(aircraft.MonitoringUntilAddressed);
    }

    [Fact]
    public void HoldLine_WithheldThenContact_MakesTheReadyCall()
    {
        AircraftState ac = MakeAircraft();
        ac.StartMonitoring(Position("OAK_TWR"));
        HoldingShortPhase phase = HoldShortOf28R();
        phase.OnStart(Ctx(ac, nowSeconds: 0));
        Assert.Empty(ac.PendingPilotTransmissions);

        ClearByContact(ac);
        TickAt(phase, Ctx(ac, nowSeconds: 10), 10);

        Assert.Contains("ready for departure", Assert.Single(ac.PendingPilotTransmissions).SpeechText);
        Assert.Equal(PilotPendingRequestKind.Takeoff, ac.PendingPilotRequest?.Kind);
    }

    [Fact]
    public void MonitorGround_ToACabAloneAiTower_RecordsTheTaxiInRequestSilently_AndTheTowerServesIt()
    {
        AiPositionConfig tower = TestAiPositions.OakTower(Zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, Zoa, 7, [tower]);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CLAND").Success);
        AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is HoldingAfterExitPhase, 400);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "MON OAK_GND").Success);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.Equal(Position("OAK_GND"), aircraft.MonitoringUntilAddressed);
        aircraft.PendingPilotTransmissions.Clear();

        aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, HasTaxiInRequest, 10);
        Assert.DoesNotContain(aircraft.PendingPilotTransmissions, t => t.SpeechText.Contains("clear of runway", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(aircraft.MonitoringUntilAddressed);

        // The tower working the cab alone can answer it (the taxi-in rule applies) and does, with the parking the pilot asked for.
        Assert.True(AnswerTaxiInRule.Applies(aircraft, engine.Scenario!.ElapsedSeconds));
        string parking = aircraft.PendingPilotRequest!.ParkingName!;
        Assert.True(engine.DispatchAiCommand(tower, AiTestFixture.Callsign, $"TAXIAUTO @{parking}").Success);

        Assert.Null(aircraft.MonitoringUntilAddressed);
    }

    [Fact]
    public void Liftoff_ClearsTheMark_WhenTheSimulatedTowerDepartsIt()
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, Zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = Position("OAK_GND");
        scenario.StudentPositionType = "GND";
        scenario.StudentLowestWorkedLevel = AtcPositionLevel.Ground;
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 28R").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            ac => ac.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.Reason: HoldShortReason.DestinationRunway },
            900
        );
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "MON OAK_TWR").Success);
        Assert.NotNull(aircraft.MonitoringUntilAddressed);

        aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => !ac.IsOnGround, 300);

        Assert.Null(aircraft.MonitoringUntilAddressed);
    }

    [Fact]
    public void StudentInstruction_WithNoStudentPosition_ClearsTheMark()
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, Zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.CommandRunDelayMinSeconds = 0;
        scenario.CommandRunDelayMaxSeconds = 0;
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "TAXIAUTO 28R").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, ac => ac.Phases?.CurrentPhase is TaxiingPhase, 60);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "MON OAK_TWR").Success);
        Assert.NotNull(aircraft.MonitoringUntilAddressed);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "HS 28R").Success);

        Assert.Null(aircraft.MonitoringUntilAddressed);
    }

    [Fact]
    public void InstructorAction_FromTheMonitoredPosition_LeavesTheMark()
    {
        (SimulationEngine engine, _, AircraftState aircraft) = MonitoredAtTheHoldLine();

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "WARPG @SIG1").Success);

        Assert.Equal(Position("OAK_TWR"), aircraft.MonitoringUntilAddressed);
    }

    [Fact]
    public void ReactionDelayedTakeoffClearance_AtTheHoldLine_TriggersNoWithheldReadyCall()
    {
        (SimulationEngine engine, _, AircraftState aircraft) = MonitoredAtTheHoldLine();
        SimScenarioState scenario = engine.Scenario!;
        scenario.CommandRunDelayMinSeconds = 5;
        scenario.CommandRunDelayMaxSeconds = 5;
        var heard = new List<string>();
        engine.PilotSpeechEmitted += (callsign, text) =>
        {
            if (callsign == AiTestFixture.Callsign)
            {
                heard.Add(text.Tts);
            }
        };
        aircraft.PendingPilotTransmissions.Clear();

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CTO").Success);
        Assert.Contains(aircraft.DeferredDispatches, d => d.IsReactionDelay);
        Assert.Null(aircraft.MonitoringUntilAddressed);

        for (int second = 0; second < 8; second++)
        {
            AiTestFixture.Tick(engine, 1);
            Assert.DoesNotContain(aircraft.PendingPilotTransmissions, t => t.SpeechText.Contains("ready for departure", StringComparison.Ordinal));
            Assert.False(aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Takeoff });
        }

        Assert.DoesNotContain(heard, line => line.Contains("ready for departure", StringComparison.Ordinal));
        Assert.Empty(aircraft.DeferredDispatches);
    }

    [Fact]
    public void ReactionDelayedClearance_WhileLinedUp_TriggersNoWithheldLinedUpCall()
    {
        AircraftState ac = MakeAircraft();
        ac.StartMonitoring(Position("OAK_TWR"));
        RunwayInfo rwy = TestRunwayFactory.Make(designator: "28R");
        var phase = new LinedUpAndWaitingPhase();
        PhaseContext ctx = Ctx(ac, rwy);
        phase.OnStart(ctx);
        TickAt(phase, ctx, 90);
        Assert.Empty(ac.PendingPilotTransmissions);

        // The tower's instruction is accepted (the mark clears at issue) but waits out its reaction delay.
        ac.StopMonitoring();
        DeferredDispatch pending = ReactionDelayed();
        ac.DeferredDispatches.Add(pending);
        TickAt(phase, ctx, 91);
        Assert.Empty(ac.PendingPilotTransmissions);

        ac.DeferredDispatches.Remove(pending);
        TickAt(phase, ctx, 92);
        Assert.Contains("ready", Assert.Single(ac.PendingPilotTransmissions).SpeechText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void StopAndGoLiftoff_ClearsTheMark()
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, Zoa, 7, []);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "SG").Success);
        AircraftState aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            a => (a.Phases?.CurrentPhase is StopAndGoPhase) && a.IsOnGround,
            400
        );
        aircraft.StartMonitoring(Position("OAK_TWR"));

        aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, a => !a.IsOnGround, 300);

        Assert.Null(aircraft.MonitoringUntilAddressed);
    }

    [Fact]
    public void AirborneWarp_ClearsTheMark()
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, Zoa, 7, []);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.StartMonitoring(Position("OAK_TWR"));

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "WARP OAK 270 3000 120").Success);

        Assert.False(aircraft.IsOnGround);
        Assert.Null(aircraft.MonitoringUntilAddressed);
    }

    [Fact]
    public void InitialCallup_WithheldThenCleared_WaitsOutAPendingReactionDelay()
    {
        AircraftState ac = MakeAircraft(isVfr: true, parkingSpot: "KILO RAMP");
        ac.StartMonitoring(Position("OAK_GND"));
        var phase = new AtParkingPhase();
        PhaseContext ctx = Ctx(ac);
        phase.OnStart(ctx);
        TickAt(phase, ctx, 5);
        Assert.Empty(ac.PendingPilotTransmissions);

        // Ground's taxi clearance is accepted (the mark clears at issue) but waits out its reaction delay.
        ac.StopMonitoring();
        DeferredDispatch pending = ReactionDelayed();
        ac.DeferredDispatches.Add(pending);
        TickAt(phase, ctx, 6);
        Assert.Empty(ac.PendingPilotTransmissions);

        ac.DeferredDispatches.Remove(pending);
        TickAt(phase, ctx, 7);
        Assert.Contains("at kilo ramp", Assert.Single(ac.PendingPilotTransmissions).SpeechText, StringComparison.OrdinalIgnoreCase);
    }

    private static DeferredDispatch ReactionDelayed() =>
        new(5, new CompoundCommand([new ParsedBlock(null, [new FrequencyChangeApprovedCommand()])])) { IsReactionDelay = true };

    [Fact]
    public void Liftoff_AfterADelayedTakeoffClearance_EndsTheWithheldCallsStamp()
    {
        (SimulationEngine engine, _, AircraftState aircraft) = MonitoredAtTheHoldLine();
        Assert.NotNull(aircraft.MonitorWithheldCallAtSeconds);
        SimScenarioState scenario = engine.Scenario!;
        scenario.CommandRunDelayMinSeconds = 5;
        scenario.CommandRunDelayMaxSeconds = 5;

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CTO").Success);
        aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, a => !a.IsOnGround, 300);

        Assert.Null(aircraft.MonitoringUntilAddressed);
        Assert.Null(aircraft.MonitorWithheldCallAtSeconds);
    }

    [Fact]
    public void GoAround_ClearsTheMark()
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, Zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        // The student works the tower; the pilot monitors ground, so the student's go-around does not address it.
        scenario.StudentPosition = Position("OAK_TWR");
        scenario.CommandRunDelayMinSeconds = 5;
        scenario.CommandRunDelayMaxSeconds = 5;
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.StartMonitoring(Position("OAK_GND"));
        aircraft.MonitorWithheldCallAtSeconds = scenario.ElapsedSeconds;

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "GA").Success);
        Assert.Equal(Position("OAK_GND"), aircraft.MonitoringUntilAddressed);
        Assert.NotNull(aircraft.MonitorWithheldCallAtSeconds);

        aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, a => a.Phases?.CurrentPhase is GoAroundPhase, 15);

        Assert.Null(aircraft.MonitoringUntilAddressed);
        Assert.Null(aircraft.MonitorWithheldCallAtSeconds);
    }

    /// <summary>An EC35 on OAK's HELI pad, standalone engine (no student, no AI).</summary>
    private static (SimulationEngine Engine, AircraftState Heli) HeliAtHeli()
    {
        var groundData = new TestAirportGroundData();
        AirportGroundLayout layout = groundData.GetLayout("OAK") ?? throw new InvalidOperationException("no OAK layout");
        GroundNode heliSpot = layout.FindSpotByName("HELI") ?? throw new InvalidOperationException("no HELI spot");
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "test-monitor-heli",
                ScenarioName = "Monitor helicopter",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
            },
        };
        var heli = new AircraftState
        {
            Callsign = "TEST1",
            AircraftType = "EC35",
            Position = heliSpot.Position,
            TrueHeading = new TrueHeading(280),
            TrueTrack = new TrueHeading(280),
            Altitude = 6,
            IndicatedAirspeed = 0,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "KOAK" },
            Phases = new PhaseList(),
        };
        heli.Phases.Add(new AtParkingPhase());
        heli.Phases.Start(CommandDispatcher.BuildMinimalContext(heli, ActiveRunways.Empty, layout));
        engine.World.AddAircraft(heli);
        return (engine, heli);
    }

    [Fact]
    public void AirTaxi_KeepsTheMarkAirborne_AndHoldsTheOpenRequestsFollowUps()
    {
        (SimulationEngine engine, AircraftState heli) = HeliAtHeli();
        // The student works the tower; the pilot monitors ground, so the student's ATXI does not address it.
        engine.Scenario!.StudentPosition = Position("OAK_TWR");
        heli.StartMonitoring(Position("OAK_GND"));

        Assert.True(engine.SendCommand("TEST1", "ATXI @FDX1").Success);
        for (int t = 0; (t < 60) && heli.IsOnGround; t++)
        {
            engine.TickOneSecond();
        }

        Assert.False(heli.IsOnGround);
        Assert.IsType<AirTaxiPhase>(heli.Phases!.CurrentPhase);
        Assert.Equal(Position("OAK_GND"), heli.MonitoringUntilAddressed);
        heli.PendingPilotTransmissions.Clear();
        // An open request that is not moot airborne (a surface request closes at liftoff), made while air-taxiing.
        PilotRequestTracker.RecordRequest(
            heli,
            PilotPendingRequestKind.InitialContact,
            0,
            new PilotSpeechText("Ground, with you.", "Ground, test one, with you."),
            PilotRequestContext.Facility("Ground")
        );

        Assert.False(PilotRequestTracker.TryQueueFollowUp(heli, 5000, null, _ => null));
        Assert.Empty(heli.PendingPilotTransmissions);
        Assert.True(heli.PendingPilotRequest!.IsOpen);
    }

    [Fact]
    public void HelicopterTakeoff_ClearsTheMark()
    {
        (SimulationEngine engine, AircraftState heli) = HeliAtHeli();
        Assert.True(engine.SendCommand("TEST1", "ATXI 28R").Success);
        for (int t = 0; (t < 600) && (heli.Phases?.CurrentPhase is not HoldingShortPhase); t++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<HoldingShortPhase>(heli.Phases!.CurrentPhase);
        SimScenarioState scenario = engine.Scenario!;
        // The student works the tower; the pilot monitors ground, so the student's takeoff clearance does not address it.
        scenario.StudentPosition = Position("OAK_TWR");
        scenario.CommandRunDelayMinSeconds = 5;
        scenario.CommandRunDelayMaxSeconds = 5;
        heli.StartMonitoring(Position("OAK_GND"));
        heli.MonitorWithheldCallAtSeconds = scenario.ElapsedSeconds;

        Assert.True(engine.SendCommand("TEST1", "CTO").Success);
        Assert.Equal(Position("OAK_GND"), heli.MonitoringUntilAddressed);
        Assert.NotNull(heli.MonitorWithheldCallAtSeconds);

        for (int t = 0; (t < 120) && (heli.Phases?.CurrentPhase is not HelicopterTakeoffPhase); t++)
        {
            engine.TickOneSecond();
        }

        Assert.IsType<HelicopterTakeoffPhase>(heli.Phases!.CurrentPhase);
        Assert.Null(heli.MonitoringUntilAddressed);
        Assert.Null(heli.MonitorWithheldCallAtSeconds);
    }

    // --- A pilot monitoring an AI Ground still calls the delivery student ---

    /// <summary>An IFR C172 on OAK's SIG1 stand with no clearance yet.</summary>
    private const string IfrDepartureAtSig1 = """
        {
          "id": "monitor-clearance",
          "name": "Monitoring departure with no clearance",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "SIG1" },
              "flightplan": {
                "rules": "IFR", "departure": "KOAK", "destination": "KLAX", "cruiseAltitude": 9000,
                "cruiseSpeed": 110, "route": "", "remarks": "", "aircraftType": "C172"
              }
            }
          ]
        }
        """;

    /// <summary>
    /// The IFR departure on the stand under an AI Ground (observer) at OAK, monitoring that Ground, with the solo student on
    /// <paramref name="studentCallsign"/> (none when null); the pilot's lines heard on frequency are collected.
    /// </summary>
    private (SimulationEngine Engine, AircraftState Aircraft, List<string> Heard) MonitoringAiGroundAtTheStand(string? studentCallsign)
    {
        SimulationEngine engine = AiTestFixture.Load(IfrDepartureAtSig1, Zoa, 7, [TestAiPositions.OakGround(Zoa)]);
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        if (studentCallsign is not null)
        {
            scenario.StudentPosition = Position(studentCallsign);
            scenario.StudentPositionType = "GND";
        }

        var heard = new List<string>();
        engine.TerminalEntryEmitted += entry =>
        {
            if ((entry.Kind == "SayPilot") && string.Equals(entry.Callsign, AiTestFixture.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                heard.Add(entry.Message);
            }
        };
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.StartMonitoring(Position("OAK_GND"));
        return (engine, aircraft, heard);
    }

    [Fact]
    public void MonitoringAnAiGround_AsksTheDeliveryStudentAloudForItsClearance_AndItsAnswerClosesTheRequest()
    {
        (SimulationEngine engine, AircraftState aircraft, List<string> heard) = MonitoringAiGroundAtTheStand("OAK_DEL");
        string delivery = Zoa.FindPositionByCallsign("OAK_DEL", null)!.RadioName.Trim();

        aircraft = AiTestFixture.TickUntil(
            engine,
            AiTestFixture.Callsign,
            a => a.PendingPilotRequest is { Kind: PilotPendingRequestKind.Clearance },
            300
        );
        AiTestFixture.Tick(engine, 15);

        Assert.Contains(heard, line => line.StartsWith($"{delivery}, at ", StringComparison.Ordinal));
        Assert.True(aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Clearance }, "no open clearance request");

        CommandResult squawk = engine.SendCommand(AiTestFixture.Callsign, "SQ 4321");
        Assert.True(squawk.Success, squawk.Message);
        Assert.False(aircraft.PendingPilotRequest!.IsOpen);
        Assert.NotNull(aircraft.Ground.ClearanceObtainedAtSeconds);
    }

    [Fact]
    public void MonitoringAnAiGround_WithNoDeliveryStudent_RecordsTheCallupToTheAiGroundSilently()
    {
        (SimulationEngine engine, AircraftState aircraft, List<string> heard) = MonitoringAiGroundAtTheStand(null);

        aircraft = AiTestFixture.TickUntil(engine, AiTestFixture.Callsign, a => a.PendingPilotRequest is { Kind: PilotPendingRequestKind.Taxi }, 300);
        AiTestFixture.Tick(engine, 15);

        Assert.Empty(heard);
        Assert.True(aircraft.PendingPilotRequest is { IsOpen: true, Kind: PilotPendingRequestKind.Taxi }, "no open taxi request");
    }
}
