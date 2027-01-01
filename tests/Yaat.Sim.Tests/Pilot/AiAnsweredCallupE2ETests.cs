using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Pilot;

/// <summary>
/// An AI-staffed position is a student stand-in: a parked aircraft calls it ready to taxi (addressed by its radio
/// name), the request opens for the AI to answer, the transmission reaches the terminal, and follow-ups re-fire —
/// while the human student's contact flag stays untouched.
/// </summary>
public class AiAnsweredCallupE2ETests
{
    private const string ParkedAtOak = """
        {
          "id": "ai-callup",
          "name": "AI answered callup",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "Parking", "parking": "SIG1" },
              "flightplan": { "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100, "route": "", "remarks": "", "aircraftType": "C172" }
            }
          ]
        }
        """;

    private const string OnFinalAtOak = """
        {
          "id": "ai-on-final",
          "name": "AI tower answers on final",
          "artccId": "ZOA",
          "primaryAirportId": "OAK",
          "aircraft": [
            {
              "id": "a1",
              "aircraftId": "N152SP",
              "aircraftType": "C172",
              "transponderMode": "C",
              "startingConditions": { "type": "OnFinal", "runway": "28R", "distanceFromRunway": 4 },
              "flightplan": { "rules": "VFR", "departure": "KOAK", "destination": "KOAK", "cruiseAltitude": 1500, "cruiseSpeed": 100, "route": "", "remarks": "", "aircraftType": "C172" }
            }
          ]
        }
        """;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public AiAnsweredCallupE2ETests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void AiGround_GetsTheReadyToTaxiCall_AndTheStudentFlagStaysFalse()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine? engine, List<string>? said) = LoadWithAiGround(solo: false, student: null);

        Tick(engine, 7);

        AircraftState ac = engine.World.GetSnapshot()[0];
        Assert.NotNull(ac.PendingPilotRequest);
        Assert.Equal(PilotPendingRequestKind.Taxi, ac.PendingPilotRequest.Kind);
        Assert.True(ac.PendingPilotRequest.IsOpen);
        Assert.Contains("Oakland Ground", ac.PendingPilotRequest.LastPilotLine, StringComparison.OrdinalIgnoreCase);
        Assert.False(ac.HasMadeInitialContact);
        Assert.Equal([TestAiPositions.OakGround(_zoa).PositionId], ac.AiInitialContactPositionIds);
        Assert.Contains(said, line => line.Contains("Oakland Ground", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AiTower_AnswersTheOnFinalCall_AndTheAircraftDoesNotAlsoCheckInWithTheStudentApproach()
    {
        if (_zoa is null)
        {
            return;
        }

        // Solo student on NorCal Approach, AI Oakland Local: an arrival spawned on final calls the tower and only the
        // tower — an aircraft on a four-mile final never makes an initial call to approach (AIM 5-4-3.a).
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        List<string> warnings = engine.LoadScenario(OnFinalAtOak, 42, MagneticDeclination.EvaluationDateUtc);
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        SimScenarioState scenario = engine.Scenario!;
        scenario.ArtccConfig = _zoa;
        scenario.SoloTrainingMode = true;
        scenario.StudentPosition = _zoa.ResolvePosition(_zoa.FindPositionByCallsign("NCT_APP", facilityHint: null)!.Id)!;
        scenario.StudentPositionType = "APP";
        AiPositionConfig aiTower = TestAiPositions.OakTower(_zoa);
        scenario.SetAiStaffedPositions([aiTower]);
        var said = new List<string>();
        engine.TerminalEntryEmitted += entry => said.Add(entry.Message);

        Tick(engine, 5);

        AircraftState ac = engine.World.GetSnapshot()[0];
        Assert.Contains(said, line => line.Contains("Oakland Tower", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(said, line => line.Contains("approach", StringComparison.OrdinalIgnoreCase));
        Assert.Equal([aiTower.PositionId], ac.AiInitialContactPositionIds);
        Assert.False(ac.HasMadeInitialContact);
    }

    [Fact]
    public void UnansweredRequest_FollowsUp_ForTheAiPosition()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine? engine, List<string>? said) = LoadWithAiGround(solo: false, student: null);

        Tick(engine, 7);
        int afterCallup = said.Count;
        Tick(engine, (int)PilotRequestTracker.NormalFollowUpDelaySeconds + 5);

        Assert.True(said.Count > afterCallup, "the unanswered taxi request should re-voice after the follow-up horizon");
    }

    [Fact]
    public void NobodyAnswering_NoCall_NoRequest()
    {
        if (_zoa is null)
        {
            return;
        }

        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(ParkedAtOak, 42, MagneticDeclination.EvaluationDateUtc);
        engine.Scenario!.ArtccConfig = _zoa;
        var said = new List<string>();
        engine.TerminalEntryEmitted += entry => said.Add(entry.Message);

        Tick(engine, 10);

        AircraftState ac = engine.World.GetSnapshot()[0];
        Assert.Null(ac.PendingPilotRequest);
        Assert.Empty(ac.AiInitialContactPositionIds);
        Assert.DoesNotContain(said, line => line.Contains("ready to taxi", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void AiCommand_ClosesTheRequest_WithoutStudentContact_AndReplaysTheSame()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine? engine, List<string> _) = LoadWithAiGround(solo: false, student: null);
        Tick(engine, 7);
        AircraftState ac = engine.World.GetSnapshot()[0];
        CompoundCommand compound = CommandParser.ParseCompound("TAXIAUTO 28R", ac.FlightPlan.Route).Value!;

        var aiCtx = new DispatchContext
        {
            GroundLayout = ac.Ground.Layout ?? engine.ResolveGroundLayout(ac),
            Rng = engine.World.Rng,
            Weather = engine.World.Weather,
            FindAircraft = engine.FindAircraft,
            ListAircraft = () => engine.World.GetSnapshot(),
            ValidateDctFixes = engine.Scenario!.ValidateDctFixes,
            AutoCrossRunwayMode = engine.Scenario.AutoCrossRunwayMode,
            AutoPullUpToParallel = engine.Scenario.AutoPullUpToParallel,
            SoloTrainingMode = engine.Scenario.SoloTrainingMode,
            SoloRpoCommandsAllowed = engine.Scenario.SoloRpoCommandsAllowed,
            RpoShowPilotSpeech = engine.Scenario.RpoShowPilotSpeech,
            TerminalEmitter = engine.EmitTerminalEntry,
            AwaitReadbacks = null,
            PilotRetuned = null,
            ArtccConfig = engine.Scenario.ArtccConfig,
            AsdexSafetyLogicConfigs = engine.Scenario.AsdexSafetyLogicConfigs,
            ToweredAirports = engine.Scenario.ToweredAirports,
            ActiveRunways = engine.Scenario.ActiveRunways,
            ScenarioElapsedSeconds = engine.Scenario.ElapsedSeconds,
            SessionStartUtc = engine.Scenario.SessionStartUtc,
            PreserveConditionals = false,
            IsScenarioScripted = true,
            IsControllerAi = true,
            FacilityHint = null,
            AtcPositions = [],
            StudentPosition = engine.Scenario.StudentPosition,
            LayoutForAirport = null,
            SpeechContextFor = _ => PilotSpeechContext.Canonical,
            ScriptedArm = null,
        };
        var capture = PreDispatchCapture.BeforeDispatch(ac, issuedByStudent: null);
        CommandResult result = CommandDispatcher.DispatchCompound(compound, ac, aiCtx);
        engine.ApplyPostDispatch(ac, compound, result, DispatchOrigin.ControllerAi, capture);

        Assert.True(result.Success, result.Message);
        Assert.False(ac.PendingPilotRequest!.IsOpen);
        Assert.False(ac.HasMadeInitialContact);
        Assert.False(ac.HasControllerAcknowledgedInitialContact);
        Assert.NotEmpty(ac.PendingPilotTransmissions);
        Assert.Contains(ac.PendingPilotTransmissions, t => t.Kind == PilotTransmissionKind.Readback);
        // The applied read-back arms the read-back gate of the frequency the pilot is tuned to, AI Ground's since its call-up:
        // another pilot cannot cut in before it.
        Assert.Equal(
            "N152SP",
            engine.World.Frequency(SimulationWorld.FrequencyKeyFor(TestAiPositions.OakGround(_zoa).Identity)).AwaitingReadbackFrom
        );

        // Replay of the same AI command from its recorded connection id lands in the same state.
        (SimulationEngine? replayEngine, List<string> _) = LoadWithAiGround(solo: false, student: null);
        Tick(replayEngine, 7);
        replayEngine.Actions.Apply(new RecordedCommand(7, "N152SP", "TAXIAUTO 28R", "AI", AiConnectionId.Format("pos")));
        AircraftState replayed = replayEngine.World.GetSnapshot()[0];
        Assert.False(replayed.PendingPilotRequest!.IsOpen);
        Assert.False(replayed.HasMadeInitialContact);
    }

    [Fact]
    public void HumanCommand_StillRegistersStudentContact()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine? engine, List<string> _) = LoadWithAiGround(solo: false, student: null);
        Tick(engine, 7);

        CommandResult result = engine.SendCommand("N152SP", "TAXIAUTO 28R");

        AircraftState ac = engine.World.GetSnapshot()[0];
        Assert.True(result.Success, result.Message);
        Assert.True(ac.HasMadeInitialContact);
        Assert.True(ac.HasControllerAcknowledgedInitialContact);
    }

    private (SimulationEngine Engine, List<string> Said) LoadWithAiGround(bool solo, TrackOwner? student)
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        List<string> warnings = engine.LoadScenario(ParkedAtOak, 42, MagneticDeclination.EvaluationDateUtc);
        Assert.DoesNotContain(warnings, w => w.Contains("error", StringComparison.OrdinalIgnoreCase));
        SimScenarioState scenario = engine.Scenario!;
        scenario.ArtccConfig = _zoa;
        scenario.SoloTrainingMode = solo;
        scenario.StudentPosition = student;
        scenario.StudentPositionType = student is null ? null : AtcPositionTypeClassifier.Classify(student.Callsign);
        scenario.SetAiStaffedPositions([TestAiPositions.OakGround(_zoa!)]);
        var said = new List<string>();
        engine.TerminalEntryEmitted += entry => said.Add(entry.Message);
        return (engine, said);
    }

    private static void Tick(SimulationEngine engine, int seconds)
    {
        for (int i = 0; i < seconds; i++)
        {
            engine.TickOneSecond();
        }
    }
}
