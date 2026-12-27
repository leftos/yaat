using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// <see cref="AircraftState.TunedPosition"/>: the position the pilot is tuned to. A CT tunes it to the target (a CT to the
/// student's own position leaves it on the student's side, null), an FCA to
/// <see cref="TrackOwner.Elsewhere"/>; no other instruction, human or AI-controller, tunes it. A handoff the student accepts
/// from another position in solo training tunes it back to the student (null). "Left the student's frequency" is a tuned
/// position that is not the student's (<see cref="AircraftState.IsTunedAwayFrom"/>).
/// </summary>
public class TunedPositionTests
{
    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public TunedPositionTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private const string StudentCallsign = "OAK_GND";

    private ArtccConfigRoot Zoa
    {
        get
        {
            if (_zoa is null)
            {
                Assert.Skip("The ZOA ARTCC config is not available");
            }

            return _zoa;
        }
    }

    private TrackOwner Position(string callsign) =>
        Zoa.ResolvePosition(Zoa.FindPositionByCallsign(callsign, null)!.Id) ?? throw new InvalidOperationException($"{callsign} does not resolve");

    /// <summary>The parked-at-OAK engine, the student working <paramref name="studentCallsign"/> (none when null).</summary>
    private (SimulationEngine Engine, AircraftState Aircraft, TrackOwner? Student) Engine(string? studentCallsign)
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, Zoa, 7, []);
        TrackOwner? student = studentCallsign is null ? null : Position(studentCallsign);
        engine.Scenario!.StudentPosition = student;
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.Null(aircraft.TunedPosition);
        return (engine, aircraft, student);
    }

    [Fact]
    public void Contact_ToAResolvablePosition_TunesToItAndLeavesTheStudent()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(StudentCallsign);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CT OAK_TWR").Success);

        Assert.Equal(Position("OAK_TWR"), aircraft.TunedPosition);
        Assert.True(aircraft.IsTunedAwayFrom(student));
    }

    [Fact]
    public void FrequencyChangeApproved_TunesElsewhere()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(StudentCallsign);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "FCA").Success);

        Assert.Equal(TrackOwner.Elsewhere, aircraft.TunedPosition);
        Assert.True(aircraft.IsTunedAwayFrom(student));
    }

    [Fact]
    public void StudentInstruction_ToAPilotOnTheStudentsSide_LeavesItUntuned()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(StudentCallsign);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "SQ 4321").Success);

        Assert.Null(aircraft.TunedPosition);
        Assert.False(aircraft.IsTunedAwayFrom(student));
    }

    private static readonly TrackOwner TowerStudent = TrackOwner.CreateStars("OAK_TWR", "OAK", 3, "T");
    private static readonly TrackOwner Nct4U = TrackOwner.CreateStars("NCT_4U", "NCT", 4, "U");
    private static readonly TrackOwner Nct4Q = TrackOwner.CreateStars("NCT_4Q", "NCT", 4, "Q");
    private static readonly Tcp TowerTcp = new(3, "T", "tcp-oak-twr", null);
    private static readonly Tcp Nct4UTcp = new(4, "U", "tcp-nct-4u", null);

    /// <summary>The parked aircraft tracked by NCT 4U and tuned to it, the student working OAK_TWR.</summary>
    private (SimulationEngine Engine, AircraftState Aircraft) HandedInEngine(bool solo)
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, Zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = TowerStudent;
        scenario.StudentTcp = TowerTcp;
        scenario.SoloTrainingMode = solo;
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.Track.Owner = Nct4U;
        aircraft.TunedPosition = Nct4U;
        return (engine, aircraft);
    }

    /// <summary>NCT 4U hands the aircraft to the student (a bare <c>HO</c>, as an RPO would) and the student takes it.</summary>
    private static void HandOffAndAccept(SimulationEngine engine, AircraftState aircraft, string how)
    {
        SimScenarioState scenario = engine.Scenario!;
        if (how == "CONVERT")
        {
            aircraft.Track.Pointout = new StarsPointout(TowerTcp, Nct4UTcp) { InitiatedAt = scenario.ElapsedSeconds };
            Assert.True(TrackEngine.HandleConvertPointout(aircraft, TowerStudent, scenario).Success);
            return;
        }

        if (how == "QTCONVERT")
        {
            var noSession = new EramEntryContext(null, Scenario: null, Redirect: null, new EramConflictState(), SweptPosition: null);
            Assert.True(EramEntryEngine.Apply(aircraft, "PO ZOA 44 ZOA 45", noSession).Success);
            var student = new EramEntryContext(TowerStudent, scenario, Redirect: null, new EramConflictState(), SweptPosition: null);
            CommandResult converted = EramEntryEngine.Apply(aircraft, "POCONVERT ZOA 44 ZOA 45", student);
            Assert.True(converted.Success, converted.Message);
            return;
        }

        CommandResult handoff = engine.SendCommand(AiTestFixture.Callsign, "HO");
        Assert.True(handoff.Success, handoff.Message);
        Assert.Same(TowerStudent, aircraft.Track.HandoffPeer);

        CommandResult accepted =
            how == "ACCEPTALL"
                ? TrackEngine.DispatchGlobal(new AcceptAllHandoffsCommand(), engine.World, scenario, TowerStudent)
                : engine.SendCommand(AiTestFixture.Callsign, "ACCEPT");
        Assert.True(accepted.Success, accepted.Message);
        Assert.True(aircraft.Track.Owner!.IsSamePositionByCallsign(TowerStudent));
    }

    [Theory]
    [InlineData("ACCEPT")]
    [InlineData("ACCEPTALL")]
    [InlineData("CONVERT")]
    [InlineData("QTCONVERT")]
    public void StudentAccept_OfAHandoffFromAnotherPosition_TunesToTheStudent(string how)
    {
        (SimulationEngine engine, AircraftState aircraft) = HandedInEngine(solo: true);
        Assert.True(aircraft.IsTunedAwayFrom(TowerStudent));

        HandOffAndAccept(engine, aircraft, how);

        Assert.Null(aircraft.TunedPosition);
        Assert.False(aircraft.IsTunedAwayFrom(TowerStudent));
    }

    [Fact]
    public void StudentAccept_OfAPilotTunedElsewhere_TunesToTheStudent()
    {
        (SimulationEngine engine, AircraftState aircraft) = HandedInEngine(solo: true);
        aircraft.TunedPosition = TrackOwner.Elsewhere;

        HandOffAndAccept(engine, aircraft, "ACCEPT");

        Assert.Null(aircraft.TunedPosition);
    }

    /// <summary>
    /// A scripted or AI contact handing the pilot to the student's position (matched by callsign) puts the pilot on the
    /// student's frequency, so the student's next instruction is heard.
    /// </summary>
    [Fact]
    public void ScriptedContact_ToTheStudentsPosition_TunesToTheStudent()
    {
        (SimulationEngine engine, AircraftState aircraft) = HandedInEngine(solo: true);
        engine.Scenario!.StudentPosition = Position("OAK_TWR");
        engine.Scenario.CommandRunDelayMinSeconds = 0;
        engine.Scenario.CommandRunDelayMaxSeconds = 0;

        CommandResult contact = engine.DispatchAiCommand(TestAiPositions.OakGround(Zoa), AiTestFixture.Callsign, "CT OAK_TWR");

        Assert.True(contact.Success, contact.Message);
        Assert.Null(aircraft.TunedPosition);
        CommandResult squawk = engine.IssueAsStudent(AiTestFixture.Callsign, "SQ 4321");
        Assert.True(squawk.Success, squawk.Message);
    }

    /// <summary>
    /// ZOA lists OAK_TWR under both NCT and O90. The NCT-side AI ground's contact resolves OAK_TWR to the NCT entry; a
    /// student working the O90 entry is still that tower, so the pilot is put on the student's frequency.
    /// </summary>
    [Fact]
    public void ScriptedContact_ToTheStudentsCallsignUnderAnotherFacility_TunesToTheStudent()
    {
        (SimulationEngine engine, AircraftState aircraft) = HandedInEngine(solo: true);
        AiPositionConfig ground = TestAiPositions.OakGround(Zoa);
        TrackOwner o90Tower = Zoa.FindPositionsByCallsign("OAK_TWR")
            .Select(p => Zoa.ResolvePosition(p.Id))
            .OfType<TrackOwner>()
            .Single(o => string.Equals(o.FacilityId, "O90", StringComparison.OrdinalIgnoreCase));
        Assert.False(string.Equals(o90Tower.FacilityId, ground.Identity.FacilityId, StringComparison.OrdinalIgnoreCase));
        engine.Scenario!.StudentPosition = o90Tower;
        engine.Scenario.CommandRunDelayMinSeconds = 0;
        engine.Scenario.CommandRunDelayMaxSeconds = 0;

        CommandResult contact = engine.DispatchAiCommand(ground, AiTestFixture.Callsign, "CT OAK_TWR");

        Assert.True(contact.Success, contact.Message);
        Assert.Null(aircraft.TunedPosition);
    }

    /// <summary>An AI position's contact to any other position is that position's transfer: it tunes the pilot to the target.</summary>
    [Fact]
    public void AiContact_ToAnotherPosition_TunesToIt()
    {
        (SimulationEngine engine, AircraftState aircraft) = HandedInEngine(solo: true);
        engine.Scenario!.StudentPosition = Position("OAK_TWR");
        engine.Scenario.CommandRunDelayMinSeconds = 0;
        engine.Scenario.CommandRunDelayMaxSeconds = 0;

        CommandResult contact = engine.DispatchAiCommand(TestAiPositions.OakGround(Zoa), AiTestFixture.Callsign, "CT OAK_GND");

        Assert.True(contact.Success, contact.Message);
        Assert.Equal("OAK_GND", aircraft.TunedPosition?.Callsign);
    }

    /// <summary>A scenario preset's contact to any other position leaves the pilot's tuning alone.</summary>
    [Fact]
    public void PresetContact_ToAnotherPosition_KeepsTheTunedPosition()
    {
        (SimulationEngine engine, AircraftState aircraft) = HandedInEngine(solo: true);
        engine.Scenario!.StudentPosition = Position("OAK_TWR");
        CompoundCommand compound = CommandParser.ParseCompound("CT OAK_GND", aircraft.FlightPlan.Route).Value!;

        CommandResult contact = CommandDispatcher.DispatchCompound(
            compound,
            aircraft,
            engine.BuildDispatchContext(aircraft, isScenarioScripted: true, isControllerAi: false, facilityHint: null)
        );

        Assert.True(contact.Success, contact.Message);
        Assert.Same(Nct4U, aircraft.TunedPosition);
    }

    /// <summary>An AI position's waited contact survives a snapshot round-trip as the AI's, and still tunes the pilot when it fires.</summary>
    [Fact]
    public void WaitedAiContact_RestoredFromASnapshot_StillTunes()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? _) = Engine(StudentCallsign);
        engine.Scenario!.CommandRunDelayMinSeconds = 0;
        engine.Scenario.CommandRunDelayMaxSeconds = 0;
        CommandResult waited = engine.DispatchAiCommand(TestAiPositions.OakGround(Zoa), AiTestFixture.Callsign, "WAIT 5 CT OAK_TWR");
        Assert.True(waited.Success, waited.Message);
        Assert.True(Assert.Single(aircraft.DeferredDispatches).IsControllerAi, "test setup: the AI's WAIT should carry the AI mark");

        SimulationEngine restored = AiTestFixture.Load(AiTestFixture.ParkedAtOak, Zoa, 7, []);
        restored.RestoreFromSnapshot(engine.CaptureSnapshot());
        AiTestFixture.Tick(restored, 10);

        Assert.Equal("OAK_TWR", restored.FindAircraft(AiTestFixture.Callsign)!.TunedPosition?.Callsign);
    }

    /// <summary>An AI position's queued contact survives a snapshot round-trip as the AI's, and still tunes the pilot when it fires.</summary>
    [Fact]
    public void QueuedAiContact_RestoredFromASnapshot_StillTunes()
    {
        (SimulationEngine engine, AircraftState aircraft) = QueuedContactEngine();
        CompoundCommand compound = CommandParser.ParseCompound($"AT {QueueFix} WAIT 5 CT NCT_APP", aircraft.FlightPlan.Route).Value!;
        CommandResult queued = CommandDispatcher.DispatchCompound(
            compound,
            aircraft,
            engine.BuildDispatchContext(aircraft, isScenarioScripted: true, isControllerAi: true, facilityHint: null)
        );
        Assert.True(queued.Success, queued.Message);
        Assert.True(Assert.Single(aircraft.Queue.Blocks).IsControllerAi, "test setup: the AI's queued block should carry the AI mark");

        (SimulationEngine restored, AircraftState _) = QueuedContactEngine();
        restored.RestoreFromSnapshot(engine.CaptureSnapshot());
        AircraftState fired = restored.FindAircraft(QueueCallsign)!;
        for (int second = 0; (second < 20) && (fired.TunedPosition is null); second++)
        {
            restored.TickOneSecond();
        }

        Assert.Equal("NCT_APP", fired.TunedPosition?.Callsign);
    }

    private const string QueueFix = "SUNOL";
    private const string QueueCallsign = "SWA100";

    /// <summary>A bare engine on the ZOA config with no student and one airliner over the queue's fix.</summary>
    private (SimulationEngine Engine, AircraftState Aircraft) QueuedContactEngine()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "queued-ai-contact",
                ScenarioName = "Queued AI contact",
                RngSeed = 1,
                OriginalScenarioJson = "{}",
            },
        };
        engine.Scenario.ArtccConfig = Zoa;
        (double lat, double lon) = NavigationDatabase.Instance.GetFixPosition(QueueFix)!.Value;
        var aircraft = new AircraftState
        {
            Callsign = QueueCallsign,
            AircraftType = "B738",
            Position = new LatLon(lat, lon),
            TrueHeading = new TrueHeading(280),
            TrueTrack = new TrueHeading(280),
            Altitude = 8000,
            IndicatedAirspeed = 250,
            IsOnGround = false,
            FlightPlan = new AircraftFlightPlan
            {
                Destination = "OAK",
                FlightRules = "IFR",
                HasFlightPlan = true,
            },
            Track = new AircraftTrack(),
        };
        engine.World.AddAircraft(aircraft);
        return (engine, aircraft);
    }

    [Fact]
    public void Accept_OutsideSoloTraining_DoesNotTune()
    {
        (SimulationEngine engine, AircraftState aircraft) = HandedInEngine(solo: false);

        HandOffAndAccept(engine, aircraft, "ACCEPT");

        Assert.Same(Nct4U, aircraft.TunedPosition);
    }

    [Fact]
    public void Accept_ByANonStudentPosition_DoesNotTune()
    {
        (SimulationEngine engine, AircraftState aircraft) = HandedInEngine(solo: true);
        aircraft.Track.HandoffPeer = Nct4Q;

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "ACCEPT").Success);

        Assert.Same(Nct4Q, aircraft.Track.Owner);
        Assert.Same(Nct4U, aircraft.TunedPosition);
    }

    [Fact]
    public void AiInstruction_DoesNotTune()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(StudentCallsign);
        CompoundCommand compound = CommandParser.ParseCompound("SQ 4321", aircraft.FlightPlan.Route).Value!;
        var capture = PreDispatchCapture.BeforeDispatch(aircraft, issuedByStudent: null);
        CommandResult result = CommandDispatcher.DispatchCompound(
            compound,
            aircraft,
            TestDispatch.Context(new Random(0), artccConfig: Zoa, isScenarioScripted: true)
        );

        engine.ApplyPostDispatch(aircraft, compound, result, DispatchOrigin.ControllerAi, capture);

        Assert.True(result.Success, result.Message);
        Assert.Null(aircraft.TunedPosition);
        Assert.False(aircraft.IsTunedAwayFrom(student));
    }

    [Fact]
    public void StudentInstruction_AfterAContact_KeepsTheContactsPosition()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(StudentCallsign);
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CT OAK_TWR").Success);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "SQ 4321").Success);

        Assert.Equal(Position("OAK_TWR"), aircraft.TunedPosition);
        Assert.True(aircraft.IsTunedAwayFrom(student));
    }

    /// <summary>
    /// In solo training, the student's contact is heard and moves the pilot to the tower; the student's next instruction
    /// is then not heard, and the pilot stays on the contact's position.
    /// </summary>
    [Fact]
    public void StudentInstruction_AfterAContact_InSolo_IsNotHeardAndKeepsTheContactsPosition()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(StudentCallsign);
        engine.Scenario!.SoloTrainingMode = true;
        uint codeBefore = aircraft.Transponder.AssignedCode;
        Assert.True(engine.IssueAsStudent(AiTestFixture.Callsign, "CT OAK_TWR").Success);

        CommandResult squawk = engine.IssueAsStudent(AiTestFixture.Callsign, "SQ 4321");

        Assert.False(squawk.Success);
        Assert.Null(squawk.Message);
        Assert.Equal(codeBefore, aircraft.Transponder.AssignedCode);
        Assert.Equal(Position("OAK_TWR"), aircraft.TunedPosition);
        Assert.True(aircraft.IsTunedAwayFrom(student));
    }

    [Fact]
    public void HumanInstruction_WithNoStudentPosition_DoesNotTune()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(studentCallsign: null);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "SQ 4321").Success);

        Assert.Null(student);
        Assert.Null(aircraft.TunedPosition);
        Assert.False(aircraft.IsTunedAwayFrom(student));
    }

    [Fact]
    public void QueuedContact_TunesOnceItFires()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(StudentCallsign);
        engine.Scenario!.SoloTrainingMode = true;

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "WAIT 5 CT OAK_TWR").Success);
        Assert.False(aircraft.IsTunedAwayFrom(student));

        AiTestFixture.Tick(engine, 10);

        Assert.Equal(Position("OAK_TWR"), aircraft.TunedPosition);
        Assert.True(aircraft.IsTunedAwayFrom(student));
    }

    [Fact]
    public void ReactionDelayedContact_TunesAwayAtIssue()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(StudentCallsign);
        engine.Scenario!.SoloTrainingMode = true;
        engine.Scenario.CommandRunDelayMinSeconds = 10;
        engine.Scenario.CommandRunDelayMaxSeconds = 10;

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "FH 270, CT OAK_TWR").Success);
        Assert.NotEmpty(aircraft.DeferredDispatches);

        Assert.True(aircraft.IsTunedAwayFrom(student));
        CommandResult again = engine.SendCommand(AiTestFixture.Callsign, "AGAIN");
        Assert.False(again.Success);
        Assert.Equal($"{AiTestFixture.Callsign} is not on your frequency", again.Message);
    }

    [Fact]
    public void RpoReactionDelayedContact_TunesAwayOnlyOnceItFires()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(StudentCallsign);
        engine.Scenario!.SoloTrainingMode = false;
        engine.Scenario.CommandRunDelayMinSeconds = 10;
        engine.Scenario.CommandRunDelayMaxSeconds = 10;

        // A squawk, which the parked aircraft accepts, so the whole compound applies when the delay runs out.
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "SQ 4321, CT OAK_TWR").Success);
        Assert.NotEmpty(aircraft.DeferredDispatches);

        Assert.False(aircraft.IsTunedAwayFrom(student));

        AiTestFixture.Tick(engine, 12);

        Assert.Empty(aircraft.DeferredDispatches);
        Assert.Equal(Position("OAK_TWR"), aircraft.TunedPosition);
        Assert.True(aircraft.IsTunedAwayFrom(student));
    }

    [Fact]
    public void DeferredSayAgain_AfterAStudentInstruction_IsAccepted()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(StudentCallsign);
        engine.Scenario!.SoloTrainingMode = true;
        List<TerminalEntry> entries = [];
        engine.TerminalEntryEmitted += entries.Add;
        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "SQ 4321").Success);
        Assert.Null(aircraft.TunedPosition);

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "WAIT 5 AGAIN").Success);
        Assert.NotEmpty(aircraft.DeferredDispatches);
        AiTestFixture.Tick(engine, 8);

        Assert.Empty(aircraft.DeferredDispatches);
        Assert.DoesNotContain(entries, e => e.Message.Contains("could not apply", StringComparison.Ordinal));
    }

    [Fact]
    public void RpoBareContact_BackToTheStudent_IsNotTunedAway()
    {
        (SimulationEngine engine, AircraftState aircraft, TrackOwner? student) = Engine(StudentCallsign);
        engine.Scenario!.SoloTrainingMode = false;
        aircraft.Track.HandoffPeer = student;

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "CT").Success);

        Assert.Null(aircraft.TunedPosition);
        Assert.False(aircraft.IsTunedAwayFrom(student));
    }
}
