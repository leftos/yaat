using System.Globalization;
using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.ControllerAi;
using Yaat.Sim.Training;

namespace Yaat.Sim.Tests.Commands;

/// <summary>
/// MON / MONITOR, the ground hand-off without a check-in (FAA 7110.65 §2-1-17.e): its parse and canonical text, the airborne
/// refusal, the transfer side it shares with CT, its read-back, the monitoring mark it sets and what clears it, and the mark's
/// snapshot round trip. Against the committed ZOA config and real navdata.
/// </summary>
public class MonitorCommandTests
{
    private const string MonitorAirborneRefusal = "Unable, MON is for ground hand-offs; use CT";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public MonitorCommandTests()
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

    private static AircraftState GroundAircraft() =>
        new()
        {
            Callsign = "N123AB",
            AircraftType = "C172",
            IsOnGround = true,
        };

    private DispatchContext StudentCtx(double elapsedSeconds = 42, bool isControllerAi = false) =>
        TestDispatch.Context(
            new Random(0),
            soloTrainingMode: true,
            artccConfig: Zoa,
            scenarioElapsedSeconds: elapsedSeconds,
            isScenarioScripted: isControllerAi,
            isControllerAi: isControllerAi,
            studentPosition: Position("OAK_GND")
        );

    // --- Parse and canonical text ---

    [Theory]
    [InlineData("MON TWR", "TWR")]
    [InlineData("MONITOR OAK_TWR", "OAK_TWR")]
    [InlineData("MON 121.9", "121.9")]
    [InlineData("mon oak_gnd", "OAK_GND")]
    public void Monitor_WithATarget_ParsesAsMonitor(string text, string target) => AssertParses(text, new MonitorCommand(target));

    [Theory]
    [InlineData("MON")]
    [InlineData("MONITOR")]
    public void Monitor_Bare_ParsesWithNoTarget(string text) => AssertParses(text, new MonitorCommand(null));

    [Fact]
    public void Monitor_CanonicalTextIsMon()
    {
        Assert.Equal("MON OAK_TWR", CommandDescriber.DescribeCommand(new MonitorCommand("OAK_TWR")));
        Assert.Equal("MON", CommandDescriber.DescribeCommand(new MonitorCommand(null)));
        Assert.Equal(CanonicalCommandType.Monitor, CommandDescriber.ToCanonicalType(new MonitorCommand(null)));
    }

    private static void AssertParses(string text, ParsedCommand expected)
    {
        ParseResult<ParsedCommand> parsed = CommandParser.Parse(text);

        Assert.True(parsed.IsSuccess, $"'{text}' failed to parse: {parsed.Reason}");
        Assert.Equal(expected, parsed.Value);
    }

    // --- Refusals and target resolution, as CT's ---

    [Fact]
    public void Monitor_Airborne_IsRefused()
    {
        AircraftState ac = GroundAircraft();
        ac.IsOnGround = false;

        CommandResult result = ContactCommandHandler.HandleMonitor(new MonitorCommand("OAK_TWR"), ac, StudentCtx());

        Assert.False(result.Success);
        Assert.Equal(MonitorAirborneRefusal, result.Message);
        Assert.Empty(ac.PendingPilotTransmissions);
        Assert.Null(ac.TunedPosition);
        Assert.Null(ac.MonitoringUntilAddressed);
        Assert.Equal(CompletionReason.Active, ac.CompletionReason);
    }

    [Fact]
    public void Monitor_UnknownPosition_IsRefusedAsContactIs()
    {
        AircraftState ac = GroundAircraft();

        CommandResult result = ContactCommandHandler.HandleMonitor(new MonitorCommand("ZZZ_TWR"), ac, StudentCtx());

        Assert.False(result.Success);
        Assert.Equal("unknown position ZZZ_TWR", result.Message);
        Assert.Null(ac.MonitoringUntilAddressed);
    }

    [Fact]
    public void Monitor_NoArgument_AutoResolvesToTheHandoffPeer()
    {
        AircraftState ac = GroundAircraft();
        ac.Track.HandoffPeer = Position("OAK_TWR");

        Assert.True(ContactCommandHandler.HandleMonitor(new MonitorCommand(null), ac, StudentCtx()).Success);

        Assert.Equal("OAK_TWR", ac.TunedPosition?.Callsign);
        Assert.Equal("OAK_TWR", ac.MonitoringUntilAddressed?.Callsign);
    }

    [Fact]
    public void QueuedMonitor_IsJudgedWhenItFires()
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.OnFinalAtOak, Zoa, 7, []);
        engine.Scenario!.StudentPosition = Position("OAK_TWR");
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;

        Assert.True(engine.SendCommand(AiTestFixture.Callsign, "WAIT 5 MON OAK_GND").Success);
        AiTestFixture.Tick(engine, 10);

        Assert.False(aircraft.IsOnGround);
        Assert.Null(aircraft.MonitoringUntilAddressed);
        Assert.Null(aircraft.TunedPosition);
    }

    [Fact]
    public void StudentMonitor_ToAPilotTunedElsewhere_IsNotApplied()
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, Zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = Position("OAK_TWR");
        scenario.SoloTrainingMode = true;
        scenario.CommandRunDelayMinSeconds = 0;
        scenario.CommandRunDelayMaxSeconds = 0;
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.TunedPosition = Position("OAK_GND");

        CommandResult result = engine.IssueAsStudent(AiTestFixture.Callsign, "MON OAK_TWR");

        Assert.False(result.Success);
        Assert.Null(result.Message);
        Assert.Equal(Position("OAK_GND"), aircraft.TunedPosition);
        Assert.Null(aircraft.MonitoringUntilAddressed);
    }

    // --- The transfer side, as CT's ---

    [Fact]
    public void StudentMonitor_ToTheTower_TunesStampsTheHandOffAndStartsTheTakeoffClock()
    {
        AircraftState ac = GroundAircraft();

        Assert.True(ContactCommandHandler.HandleMonitor(new MonitorCommand("OAK_TWR"), ac, StudentCtx(42)).Success);

        Assert.Equal(Position("OAK_TWR"), ac.TunedPosition);
        Assert.Equal(CompletionReason.HandedOff, ac.CompletionReason);
        Assert.Equal(42, ac.CompletedAtSeconds);
        Assert.Equal("OAK_TWR", ac.CompletionDetail);
        Assert.Equal(42, ac.Ground.LeftStudentFrequencyAtSeconds);
        Assert.False(ac.Ground.ReleasedToGround);
    }

    [Fact]
    public void Monitor_ToGround_ReleasesToGroundWithoutTheTakeoffClock()
    {
        AircraftState ac = GroundAircraft();

        Assert.True(
            ContactCommandHandler
                .HandleMonitor(new MonitorCommand("OAK_GND"), ac, StudentCtx(42) with { StudentPosition = Position("OAK_TWR") })
                .Success
        );

        Assert.True(ac.Ground.ReleasedToGround);
        Assert.Null(ac.Ground.LeftStudentFrequencyAtSeconds);
        Assert.Equal(Position("OAK_GND"), ac.TunedPosition);
    }

    [Fact]
    public void AiMonitor_TunesWithoutStamping()
    {
        AircraftState ac = GroundAircraft();

        Assert.True(ContactCommandHandler.HandleMonitor(new MonitorCommand("OAK_TWR"), ac, StudentCtx(42, isControllerAi: true)).Success);

        Assert.Equal("OAK_TWR", ac.TunedPosition?.Callsign);
        Assert.Equal(CompletionReason.Active, ac.CompletionReason);
        Assert.Null(ac.Ground.LeftStudentFrequencyAtSeconds);
    }

    // --- Read-back (7110.65 §2-1-17.e) ---

    [Fact]
    public void Readback_NamesTheFacilityWithNoFrequency()
    {
        AircraftState tower = GroundAircraft();
        AircraftState ground = GroundAircraft();

        ContactCommandHandler.HandleMonitor(new MonitorCommand("OAK_TWR"), tower, StudentCtx());
        ContactCommandHandler.HandleMonitor(new MonitorCommand("OAK_GND"), ground, StudentCtx() with { StudentPosition = Position("OAK_TWR") });

        Assert.Equal("Monitor tower, november one two three alpha bravo.", Assert.Single(tower.PendingPilotTransmissions).SpeechText);
        Assert.Equal("Monitor ground, november one two three alpha bravo.", Assert.Single(ground.PendingPilotTransmissions).SpeechText);
    }

    [Fact]
    public void Readback_EchoesAFrequencyTheInstructionGave()
    {
        double mhz = Zoa.FindPositionByCallsign("OAK_GND", null)!.Frequency / 1_000_000.0;
        string typed = mhz.ToString("0.0##", CultureInfo.InvariantCulture);
        AircraftState ac = GroundAircraft();

        Assert.True(
            ContactCommandHandler.HandleMonitor(new MonitorCommand(typed), ac, StudentCtx() with { StudentPosition = Position("OAK_TWR") }).Success
        );

        string expected = $"Monitor ground {PhraseologyVerbalizer.FrequencyToWords(mhz)}, november one two three alpha bravo.";
        Assert.Equal(expected, Assert.Single(ac.PendingPilotTransmissions).SpeechText);
        Assert.Contains(" point ", expected);
    }

    // --- The monitoring mark ---

    [Fact]
    public void Monitor_SetsTheMarkOnTheTarget()
    {
        AircraftState ac = GroundAircraft();

        Assert.True(ContactCommandHandler.HandleMonitor(new MonitorCommand("OAK_TWR"), ac, StudentCtx(42)).Success);

        Assert.Equal(Position("OAK_TWR"), ac.MonitoringUntilAddressed);
    }

    [Fact]
    public void Contact_AfterMonitor_ClearsTheMark()
    {
        AircraftState ac = GroundAircraft();
        Assert.True(ContactCommandHandler.HandleMonitor(new MonitorCommand("OAK_TWR"), ac, StudentCtx()).Success);

        Assert.True(ContactCommandHandler.HandleContact(new ContactCommand("OAK_TWR"), ac, StudentCtx()).Success);

        Assert.Null(ac.MonitoringUntilAddressed);
    }

    [Fact]
    public void FrequencyChangeApproved_AfterMonitor_ClearsTheMark()
    {
        AircraftState ac = GroundAircraft();
        Assert.True(ContactCommandHandler.HandleMonitor(new MonitorCommand("OAK_TWR"), ac, StudentCtx()).Success);

        Assert.True(ContactCommandHandler.HandleFrequencyChangeApproved(ac, StudentCtx()).Success);

        Assert.Null(ac.MonitoringUntilAddressed);
    }

    [Fact]
    public void Monitor_AfterMonitor_MovesTheMarkAndRestartsItsClock()
    {
        AircraftState ac = GroundAircraft();
        Assert.True(
            ContactCommandHandler
                .HandleMonitor(new MonitorCommand("OAK_GND"), ac, StudentCtx(10) with { StudentPosition = Position("OAK_TWR") })
                .Success
        );
        ac.MonitorWithheldCallAtSeconds = 20;

        Assert.True(ContactCommandHandler.HandleMonitor(new MonitorCommand("OAK_TWR"), ac, StudentCtx(30)).Success);

        Assert.Equal(Position("OAK_TWR"), ac.MonitoringUntilAddressed);
        Assert.Null(ac.MonitorWithheldCallAtSeconds);
    }

    [Fact]
    public void Mark_SurvivesASnapshotRoundTrip()
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, Zoa, 7, []);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.StartMonitoring(Position("OAK_TWR"));
        aircraft.MonitorWithheldCallAtSeconds = 50;
        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());

        engine.RestoreFromSnapshot(JsonSerializer.Deserialize<StateSnapshotDto>(json)!);

        AircraftState restored = engine.FindAircraft(AiTestFixture.Callsign)!;
        Assert.Equal(Position("OAK_TWR"), restored.MonitoringUntilAddressed);
        Assert.Equal(50, restored.MonitorWithheldCallAtSeconds);
    }

    [Fact]
    public void NoMark_IsLeftOutOfTheSnapshot()
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, Zoa, 7, []);

        string json = JsonSerializer.Serialize(engine.CaptureSnapshot());

        Assert.DoesNotContain("MonitoringUntilAddressed", json);
        Assert.DoesNotContain("MonitorWithheldCallAtSeconds", json);
    }
}
