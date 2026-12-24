using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Scenarios;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// The three track-automation spine steps on the bare engine: delayed handoffs fire in pre-physics, auto-accept and
/// the solo point-out approval run post-physics. They decide from engine state alone — the scenario's queue and delay,
/// the recorded CRC attendance, the consolidation hierarchy — so a plain <see cref="SimulationEngine.TickOneSecond"/>
/// over the real OAK data reaches every gate the live room reaches. Real NCT hierarchy from the ZOA config: <c>4U</c>
/// is the parent of <c>4Q</c>, and the student works <c>2B</c>.
/// </summary>
public class TrackAutomationStepTests
{
    private static readonly TrackOwner Student = TrackOwner.CreateStars("NCT_2B", "NCT", 2, "B");
    private static readonly TrackOwner Nct4Q = TrackOwner.CreateStars("NCT_4Q", "NCT", 4, "Q");
    private static readonly TrackOwner Nct4U = TrackOwner.CreateStars("NCT_4U", "NCT", 4, "U");
    private static readonly TrackOwner Zoa14 = TrackOwner.CreateEram("OAK_14_CTR", "ZOA", "14");

    /// <summary>The ZOA fixture's OAK_14_CTR position id — an ERAM center position, which has no STARS TCP.</summary>
    private const string Oak14PositionId = "01GEAT1S60WNVZ3VQXP7TSQF84";

    /// <summary>The ZOA fixture's OAK_44_CTR position id — a different ERAM sector in the same facility.</summary>
    private const string Oak44PositionId = "01GEDY9GFPYGVME1Y21ZGZYFG5";

    /// <summary>NCT's Area A TCP — a code other STARS facilities also use for their own M sector.</summary>
    private static readonly TrackOwner Nct1M = TrackOwner.CreateStars("SJC_M_APP", "NCT", 1, "M");

    /// <summary>O90's 1M: the same subset and sector as <see cref="Nct1M"/> in another facility.</summary>
    private static readonly TrackOwner O90Bay1M = TrackOwner.CreateStars("BAY_M_APP", "O90", 1, "M");

    /// <summary>NCT 2W, which consolidates up through 2B and never onto the student's 1M.</summary>
    private static readonly TrackOwner Nct2W = TrackOwner.CreateStars("SFO_W_APP", "NCT", 2, "W");

    /// <summary>NCT 1Q, a sector whose default consolidation parent is the student's 1M.</summary>
    private static readonly TrackOwner Nct1Q = TrackOwner.CreateStars("SJC_Q_APP", "NCT", 1, "Q");

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public TrackAutomationStepTests()
    {
        TestVnasData.EnsureInitialized();
    }

    private SimulationEngine? Engine()
    {
        if (_zoa is null)
        {
            return null;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        SimScenarioState scenario = engine.Scenario!;
        scenario.StudentPosition = Student;
        scenario.StudentTcp = TrackResolver.FindTcpByCode(scenario, "2B")!;

        // The scenario's ATC positions are what resolves a handoff target to a TCP, and therefore what lets the
        // attendance and consolidation gates see the target at all.
        scenario.AtcPositions.Add(
            new ResolvedAtcPosition
            {
                Source = new ScenarioAtc(),
                Owner = Nct4U,
                Tcp = TrackResolver.FindTcpByCode(scenario, "4U")!,
            }
        );
        scenario.AtcPositions.Add(
            new ResolvedAtcPosition
            {
                Source = new ScenarioAtc(),
                Owner = Nct4Q,
                Tcp = TrackResolver.FindTcpByCode(scenario, "4Q")!,
            }
        );
        return engine;
    }

    /// <summary>The lines the room would print, captured as the engine emits them.</summary>
    private static List<string> CaptureTerminal(SimulationEngine engine)
    {
        var lines = new List<string>();
        engine.TerminalEntryEmitted += entry => lines.Add(entry.Message);
        return lines;
    }

    private static AircraftState Owned(SimulationEngine engine, TrackOwner owner)
    {
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.Track.Owner = owner;
        return aircraft;
    }

    /// <summary>
    /// An airborne track near OAK, held at <paramref name="feetAboveField"/> above the field elevation the ERAM coverage
    /// check resolves for it, owned by <paramref name="owner"/>.
    /// </summary>
    private static AircraftState AirborneOwned(SimulationEngine engine, TrackOwner owner, double feetAboveField)
    {
        AircraftState aircraft = AiTestFixture.Airborne("AAL1", 37.75, -122.25, 0);
        aircraft.Altitude = FieldElevationResolver.Resolve(aircraft, NavigationDatabase.Instance) + feetAboveField;
        aircraft.Targets.TargetAltitude = aircraft.Altitude;
        aircraft.Track.Owner = owner;
        engine.World.AddAircraft(aircraft);
        return aircraft;
    }

    /// <summary>Replaces the engine's attended positions with <paramref name="positionIds"/> through the recorded path.</summary>
    private static void AttendPositions(SimulationEngine engine, params string[] positionIds) =>
        engine.Actions.IssueDerived(new RecordedAttendanceChange(engine.Scenario!.ElapsedSeconds, positionIds));

    /// <summary>Makes <paramref name="student"/> the room's student, resolving its TCP code from the ZOA fixture.</summary>
    private static void StudentWorks(SimScenarioState scenario, TrackOwner student, string tcpCode)
    {
        scenario.StudentPosition = student;
        scenario.StudentTcp = TrackResolver.FindTcpByCode(scenario, tcpCode);
    }

    [Fact]
    public void DelayedHandoffFiresAtItsSecond()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        AircraftState aircraft = Owned(engine, Student);
        List<string> lines = CaptureTerminal(engine);
        scenario.DelayedHandoffQueue.Add(
            new DelayedHandoff
            {
                Callsign = AiTestFixture.Callsign,
                Target = Nct4U,
                FireAtSeconds = 3,
            }
        );

        AiTestFixture.Tick(engine, 2);

        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.Single(scenario.DelayedHandoffQueue);

        AiTestFixture.Tick(engine, 1);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.HandoffPeer!.MatchesPosition(Nct4U));
        Assert.Equal(3, aircraft.Track.HandoffInitiatedAt);
        Assert.Empty(scenario.DelayedHandoffQueue);
        Assert.Contains(lines, line => line.Contains("[AutoTrack] Delayed handoff initiated", StringComparison.Ordinal));
    }

    [Fact]
    public void DelayedHandoffToATargetConsolidatedUnderAnAttendedTcpIsHeld()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        AircraftState aircraft = Owned(engine, Student);
        AttendanceTestSupport.Attend(engine, "4U");
        scenario.DelayedHandoffQueue.Add(
            new DelayedHandoff
            {
                Callsign = AiTestFixture.Callsign,
                Target = Nct4Q,
                FireAtSeconds = 3,
            }
        );

        AiTestFixture.Tick(engine, 6);

        // 4Q is unattended, so its airspace is worked by 4U — handing it off would be a handoff to the controller
        // who already owns it.
        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.Single(scenario.DelayedHandoffQueue);

        AttendanceTestSupport.Attend(engine, "4U", "4Q");
        AiTestFixture.Tick(engine, 1);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.HandoffPeer!.MatchesPosition(Nct4Q));
        Assert.Empty(scenario.DelayedHandoffQueue);
    }

    [Fact]
    public void PendingHandoffToAnUnattendedPositionAutoAcceptsAfterTheDelay()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        StudentWorks(scenario, Nct1M, "1M");
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = AirborneOwned(engine, Nct1M, 5000);
        List<string> lines = CaptureTerminal(engine);
        aircraft.Track.HandoffPeer = Nct4U;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 4);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct1M));

        AiTestFixture.Tick(engine, 1);

        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct4U));
        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.Null(aircraft.Track.HandoffInitiatedAt);
        Assert.Null(aircraft.Track.HandoffRedirectedBy);
        Assert.True(aircraft.Track.HandoffAccepted);
        Assert.NotNull(aircraft.Eram.RecentHandoffPreviousOwner);
        Assert.True(aircraft.Eram.RecentHandoffPreviousOwner!.MatchesPosition(Nct1M));
        Assert.Contains(lines, line => line.Contains("[AutoAccept] Handoff accepted", StringComparison.Ordinal));
    }

    [Fact]
    public void PendingHandoffToAnAttendedPositionIsLeftForTheHuman()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AttendanceTestSupport.Attend(engine, "4U");
        AircraftState aircraft = AirborneOwned(engine, Student, 5000);
        aircraft.Track.HandoffPeer = Nct4U;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 10);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Student));
    }

    [Fact]
    public void PendingHandoffToAnAttendedEramCenterIsLeftForTheHuman()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AttendPositions(engine, Oak14PositionId);
        Assert.True(TrackEngine.IsHandoffPeerControlledByCrc(Zoa14, scenario, engine.Attendance, engine.ConsolidationState));
        AircraftState aircraft = AirborneOwned(engine, Student, 5000);
        aircraft.Track.HandoffPeer = Zoa14;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 10);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Student));
    }

    [Fact]
    public void PendingHandoffToAnUnattendedEramCenterAutoAcceptsAfterTheDelay()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AttendPositions(engine, Oak44PositionId);
        Assert.False(TrackEngine.IsHandoffPeerControlledByCrc(Zoa14, scenario, engine.Attendance, engine.ConsolidationState));
        AircraftState aircraft = AirborneOwned(engine, Student, 5000);
        aircraft.Track.HandoffPeer = Zoa14;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 10);

        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Zoa14));
    }

    [Fact]
    public void SoloModeLeavesTheStudentsOwnHandoffPendingAndFloorsTheDelayAtFiveSeconds()
    {
        if (Engine() is not { } toStudent)
        {
            return;
        }

        SimScenarioState studentScenario = toStudent.Scenario!;
        StudentWorks(studentScenario, Nct1M, "1M");
        studentScenario.SoloTrainingMode = true;
        studentScenario.AutoAcceptDelay = TimeSpan.Zero;
        AircraftState handedToStudent = AirborneOwned(toStudent, Nct4U, 5000);
        handedToStudent.Track.HandoffPeer = Nct1M;
        handedToStudent.Track.HandoffInitiatedAt = studentScenario.ElapsedSeconds;

        AiTestFixture.Tick(toStudent, 10);

        Assert.NotNull(handedToStudent.Track.HandoffPeer);
        Assert.True(handedToStudent.Track.Owner!.MatchesPosition(Nct4U));

        SimulationEngine toAi = Engine()!;
        SimScenarioState aiScenario = toAi.Scenario!;
        StudentWorks(aiScenario, Nct1M, "1M");
        aiScenario.SoloTrainingMode = true;
        aiScenario.AutoAcceptDelay = TimeSpan.Zero;
        AircraftState handedToAi = AirborneOwned(toAi, Nct1M, 5000);
        handedToAi.Track.HandoffPeer = Nct4U;
        handedToAi.Track.HandoffInitiatedAt = aiScenario.ElapsedSeconds;

        AiTestFixture.Tick(toAi, 4);

        Assert.NotNull(handedToAi.Track.HandoffPeer);

        AiTestFixture.Tick(toAi, 1);

        Assert.Null(handedToAi.Track.HandoffPeer);
        Assert.True(handedToAi.Track.Owner!.MatchesPosition(Nct4U));
    }

    [Fact]
    public void OnGroundHandoffIsNeverAutoAccepted()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = Owned(engine, Student);
        aircraft.Track.HandoffPeer = Zoa14;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 10);

        Assert.True(aircraft.IsOnGround);
        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Student));
    }

    [Fact]
    public void HandoffBelowEramCoverageFloorIsNeverAutoAccepted()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = AirborneOwned(engine, Student, 1000);
        aircraft.Track.HandoffPeer = Zoa14;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 10);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Student));
    }

    [Fact]
    public void HandoffAboveEramCoverageFloorAutoAccepts()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = AirborneOwned(engine, Student, 2000);
        aircraft.Track.HandoffPeer = Zoa14;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 5);

        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Zoa14));
    }

    [Fact]
    public void QtCoastTrackHandoffIsNeverAutoAccepted()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = AirborneOwned(engine, Student, 5000);
        AircraftEramState eram = aircraft.Eram;
        eram.IsCoastTrack = true;
        eram.CoastLat = aircraft.Position.Lat;
        eram.CoastLon = aircraft.Position.Lon;
        eram.CoastStartSeconds = scenario.ElapsedSeconds;
        eram.CoastAltitude = (int)(aircraft.Altitude / 100);
        eram.CoastSpeed = 250;
        eram.CoastTrueCourse = 90;
        aircraft.Track.HandoffPeer = Zoa14;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 10);

        Assert.True(aircraft.Eram.IsCoastTrack);
        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Student));
    }

    [Fact]
    public void GuardAppliesToStarsHandoffs()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        StudentWorks(scenario, Nct1M, "1M");
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = AirborneOwned(engine, Nct1M, 1000);
        aircraft.Track.HandoffPeer = Nct4U;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 10);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct1M));
    }

    /// <summary>
    /// With auto-accept turned off the delay no longer decides a handoff between two positions the student does not
    /// work: that pair auto-accepts on the five-second floor. A handoff the student sends stays pending, because it
    /// follows the operator's delay, which is off.
    /// </summary>
    [Fact]
    public void AutoAcceptDisabledOutsideSolo_AcceptsOnlyANonStudentHandoff()
    {
        if (Engine() is not { } fromStudent)
        {
            return;
        }

        SimScenarioState studentScenario = fromStudent.Scenario!;
        StudentWorks(studentScenario, Nct1M, "1M");
        studentScenario.AutoAcceptDelay = TimeSpan.Zero;
        AircraftState sentByStudent = AirborneOwned(fromStudent, Nct1M, 5000);
        sentByStudent.Track.HandoffPeer = Nct4U;
        sentByStudent.Track.HandoffInitiatedAt = studentScenario.ElapsedSeconds;

        AiTestFixture.Tick(fromStudent, 10);

        Assert.NotNull(sentByStudent.Track.HandoffPeer);
        Assert.True(sentByStudent.Track.Owner!.MatchesPosition(Nct1M));

        SimulationEngine betweenOthers = Engine()!;
        SimScenarioState otherScenario = betweenOthers.Scenario!;
        StudentWorks(otherScenario, Nct1M, "1M");
        otherScenario.AutoAcceptDelay = TimeSpan.Zero;
        AircraftState betweenNonStudentPositions = AirborneOwned(betweenOthers, Nct4U, 5000);
        betweenNonStudentPositions.Track.HandoffPeer = Nct4Q;
        betweenNonStudentPositions.Track.HandoffInitiatedAt = otherScenario.ElapsedSeconds;

        AiTestFixture.Tick(betweenOthers, 4);

        Assert.NotNull(betweenNonStudentPositions.Track.HandoffPeer);

        AiTestFixture.Tick(betweenOthers, 1);

        Assert.Null(betweenNonStudentPositions.Track.HandoffPeer);
        Assert.True(betweenNonStudentPositions.Track.Owner!.MatchesPosition(Nct4Q));
    }

    [Fact]
    public void NonStudentHandoff_WithAutoAcceptOff_AcceptsAfterFiveSeconds()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        StudentWorks(scenario, Nct1M, "1M");
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(-1);
        AircraftState aircraft = AirborneOwned(engine, Nct4U, 5000);
        aircraft.Track.HandoffPeer = Nct4Q;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 4);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct4U));

        AiTestFixture.Tick(engine, 1);

        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct4Q));
    }

    [Fact]
    public void NonStudentHandoff_WithALongDelay_AcceptsAfterFiveSeconds()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        StudentWorks(scenario, Nct1M, "1M");
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(30);
        AircraftState aircraft = AirborneOwned(engine, Nct4U, 5000);
        aircraft.Track.HandoffPeer = Nct4Q;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 4);

        Assert.NotNull(aircraft.Track.HandoffPeer);

        AiTestFixture.Tick(engine, 1);

        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct4Q));
    }

    [Fact]
    public void HandoffToTheStudent_OutsideSolo_IsNeverAutoAccepted()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = AirborneOwned(engine, Nct4U, 5000);
        aircraft.Track.HandoffPeer = Student;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 30);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct4U));
    }

    [Fact]
    public void HandoffFromTheStudent_WithAutoAcceptOff_StaysPending()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        StudentWorks(scenario, Nct1M, "1M");
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(-1);
        AircraftState aircraft = AirborneOwned(engine, Nct1M, 5000);
        aircraft.Track.HandoffPeer = Nct4U;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 30);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct1M));
    }

    [Fact]
    public void HandoffFromTheStudent_FollowsTheDelay()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        StudentWorks(scenario, Nct1M, "1M");
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(10);
        AircraftState aircraft = AirborneOwned(engine, Nct1M, 5000);
        aircraft.Track.HandoffPeer = Nct4U;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 9);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct1M));

        AiTestFixture.Tick(engine, 1);

        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct4U));
    }

    /// <summary>
    /// O90's 1M is the same subset and sector as the student's NCT 1M in another facility, so it is a position the
    /// student does not work: a handoff it sends to a non-student sector accepts on the five-second floor.
    /// </summary>
    [Fact]
    public void HandoffFromAnotherFacilitysSameCodeSector_ToANonStudentSector_AcceptsAtFiveSeconds()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        StudentWorks(scenario, Nct1M, "1M");
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(-1);
        AircraftState aircraft = AirborneOwned(engine, O90Bay1M, 5000);
        aircraft.Track.HandoffPeer = Nct2W;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 4);

        Assert.NotNull(aircraft.Track.HandoffPeer);

        AiTestFixture.Tick(engine, 1);

        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct2W));
    }

    /// <summary>
    /// A handoff to O90's 1M — another facility's sector at the student's subset and sector code — is not a handoff to
    /// the student, so it accepts on the five-second floor.
    /// </summary>
    [Fact]
    public void HandoffToAnotherFacilitysSameCodeSector_AcceptsAtFiveSeconds()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        StudentWorks(scenario, Nct1M, "1M");
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(-1);
        AircraftState aircraft = AirborneOwned(engine, Nct2W, 5000);
        aircraft.Track.HandoffPeer = O90Bay1M;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 4);

        Assert.NotNull(aircraft.Track.HandoffPeer);

        AiTestFixture.Tick(engine, 1);

        Assert.Null(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(O90Bay1M));
    }

    /// <summary>
    /// NCT 1Q's airspace consolidates onto the student's 1M while nobody works either: the student works it even
    /// disconnected, so a handoff to it waits for the student.
    /// </summary>
    [Fact]
    public void HandoffToASectorConsolidatedIntoTheStudent_StudentDisconnected_IsNeverAutoAccepted()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        StudentWorks(scenario, Nct1M, "1M");
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        engine.Attendance.Clear();
        AircraftState aircraft = AirborneOwned(engine, Nct2W, 5000);
        aircraft.Track.HandoffPeer = Nct1Q;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 30);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct2W));
    }

    /// <summary>
    /// In solo mode the five-second floor is the shortest wait, not the only one: a long configured delay still governs
    /// a handoff the student sends, while a pair neither end of which is the student accepts at five seconds.
    /// </summary>
    [Fact]
    public void SoloMode_LongDelay_NonStudentPairAcceptsAtFiveSeconds()
    {
        if (Engine() is not { } betweenNonStudentPositions)
        {
            return;
        }

        SimScenarioState pairScenario = betweenNonStudentPositions.Scenario!;
        pairScenario.SoloTrainingMode = true;
        pairScenario.AutoAcceptDelay = TimeSpan.FromSeconds(30);
        AircraftState between = AirborneOwned(betweenNonStudentPositions, O90Bay1M, 5000);
        between.Track.HandoffPeer = Zoa14;
        between.Track.HandoffInitiatedAt = pairScenario.ElapsedSeconds;

        AiTestFixture.Tick(betweenNonStudentPositions, 4);

        Assert.NotNull(between.Track.HandoffPeer);

        AiTestFixture.Tick(betweenNonStudentPositions, 1);

        Assert.Null(between.Track.HandoffPeer);
        Assert.True(between.Track.Owner!.MatchesPosition(Zoa14));

        SimulationEngine fromStudent = Engine()!;
        SimScenarioState studentScenario = fromStudent.Scenario!;
        studentScenario.SoloTrainingMode = true;
        studentScenario.AutoAcceptDelay = TimeSpan.FromSeconds(30);
        AircraftState sent = AirborneOwned(fromStudent, Student, 5000);
        sent.Track.HandoffPeer = Zoa14;
        sent.Track.HandoffInitiatedAt = studentScenario.ElapsedSeconds;

        AiTestFixture.Tick(fromStudent, 29);

        Assert.NotNull(sent.Track.HandoffPeer);

        AiTestFixture.Tick(fromStudent, 1);

        Assert.Null(sent.Track.HandoffPeer);
        Assert.True(sent.Track.Owner!.MatchesPosition(Zoa14));
    }

    /// <summary>
    /// A sector whose airspace consolidates onto the student's position is one the student works, even disconnected:
    /// 4Q folds through 4U onto the student's 2B, so a handoff between them waits for the student.
    /// </summary>
    [Fact]
    public void HandoffBetweenTwoSectorsConsolidatedIntoTheStudent_StaysPending()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        engine.Attendance.Clear();
        AircraftState aircraft = AirborneOwned(engine, Nct4U, 5000);
        aircraft.Track.HandoffPeer = Nct4Q;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 30);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct4U));
    }

    [Fact]
    public void LiveFeedOwnerIsNeverAutoAccepted()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        StudentWorks(scenario, Nct1M, "1M");
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = AirborneOwned(engine, Nct1M, 5000);
        aircraft.Track.SetOwnerFromLiveFeed(Nct1M);
        aircraft.Track.HandoffPeer = Nct4U;
        aircraft.Track.HandoffInitiatedAt = scenario.ElapsedSeconds;

        AiTestFixture.Tick(engine, 10);

        Assert.NotNull(aircraft.Track.HandoffPeer);
        Assert.True(aircraft.Track.Owner!.MatchesPosition(Nct1M));
    }

    /// <summary>
    /// A point-out to a position nobody is working stays pending with no timeout, as on a real STARS display: the RPO
    /// answers it by hand (<c>OK</c> / <c>UN</c>), and nothing withdraws it or approves it on the recipient's behalf.
    /// </summary>
    [Fact]
    public void PendingPointoutToAnUnattendedRecipient_StaysPendingWithNoTimeout()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = Owned(engine, Student);
        List<string> lines = CaptureTerminal(engine);
        Tcp recipient = TrackResolver.FindTcpByCode(scenario, "4U")!;
        aircraft.Track.Pointout = new StarsPointout(recipient, scenario.StudentTcp!) { InitiatedAt = scenario.ElapsedSeconds };

        AiTestFixture.Tick(engine, 120);

        Assert.NotNull(aircraft.Track.Pointout);
        Assert.True(aircraft.Track.Pointout.IsPending);
        Assert.Equal("4U", aircraft.Track.Pointout.Recipient.ToString());
        Assert.DoesNotContain(lines, line => line.Contains("withdrawn", StringComparison.Ordinal));
    }

    [Fact]
    public void PendingPointoutToAnAttendedRecipientIsLeftForTheHuman()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AttendanceTestSupport.Attend(engine, "4U");
        AircraftState aircraft = Owned(engine, Student);
        Tcp recipient = TrackResolver.FindTcpByCode(scenario, "4U")!;
        aircraft.Track.Pointout = new StarsPointout(recipient, scenario.StudentTcp!) { InitiatedAt = scenario.ElapsedSeconds };

        AiTestFixture.Tick(engine, 40);

        Assert.True(aircraft.Track.Pointout!.IsPending);
    }

    [Fact]
    public void SoloModeLeavesAPointoutToTheStudentPending()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        // The student is the receiving controller of §5-4-7.b: they answer a point-out addressed to their own sector
        // by hand, exactly as they accept their own handoff, and nothing withdraws it out from under them.
        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.AutoAcceptDelay = TimeSpan.Zero;
        AircraftState aircraft = Owned(engine, Nct4U);
        aircraft.Track.Pointout = new StarsPointout(scenario.StudentTcp!, TrackResolver.FindTcpByCode(scenario, "4U")!)
        {
            InitiatedAt = scenario.ElapsedSeconds,
        };

        AiTestFixture.Tick(engine, 40);

        Assert.True(aircraft.Track.Pointout!.IsPending);
    }

    /// <summary>
    /// A room whose <see cref="SimScenarioState.StudentTcp"/> never resolved still knows the student's position: the
    /// recipient resolves back to it, so the student's own point-out stays pending for them.
    /// </summary>
    [Fact]
    public void SoloModeLeavesThePointoutPendingWhenOnlyTheStudentPositionResolves()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.AutoAcceptDelay = TimeSpan.Zero;
        Tcp studentTcp = scenario.StudentTcp!;
        Tcp sender = TrackResolver.FindTcpByCode(scenario, "4U")!;
        scenario.StudentTcp = null;
        AircraftState aircraft = Owned(engine, Nct4U);
        aircraft.Track.Pointout = new StarsPointout(studentTcp, sender) { InitiatedAt = scenario.ElapsedSeconds };

        AiTestFixture.Tick(engine, 40);

        Assert.True(aircraft.Track.Pointout!.IsPending);
    }

    /// <summary>
    /// Solo mode has no RPO: a point-out to a simulated position is approved after the auto-accept delay (the 5 s solo
    /// floor), where a handoff to the same position is auto-accepted.
    /// </summary>
    [Fact]
    public void SoloMode_ApprovesAPointoutToASimulatedPositionAfterTheAutoAcceptDelay()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        scenario.AutoAcceptDelay = TimeSpan.Zero;
        AircraftState aircraft = Owned(engine, Student);
        List<string> lines = CaptureTerminal(engine);
        aircraft.Track.Pointout = new StarsPointout(TrackResolver.FindTcpByCode(scenario, "4U")!, scenario.StudentTcp!)
        {
            InitiatedAt = scenario.ElapsedSeconds,
        };

        AiTestFixture.Tick(engine, 4);

        Assert.True(aircraft.Track.Pointout!.IsPending);

        AiTestFixture.Tick(engine, 1);

        Assert.NotNull(aircraft.Track.Pointout);
        Assert.True(aircraft.Track.Pointout.IsAccepted);
        string approval = Assert.Single(lines, line => line.Contains("[AutoAck]", StringComparison.Ordinal));
        Assert.Equal("[AutoAck] Pointout approved by 4U", approval);
    }

    /// <summary>
    /// Point-outs follow STARS consolidation: a point-out addressed to a TCP consolidated to the attended student
    /// position flashes to the student's position, the one working the combined airspace. The server's
    /// <c>PointoutConsolidationRedirectTests</c> covers the config's automatic hierarchy through the CRC seam; this
    /// drives the engine's own command arm with a manual override and the engine's attendance.
    /// </summary>
    [Fact]
    public void PointoutToAConsolidatedTcp_GoesToThePositionItIsConsolidatedTo()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        AircraftState aircraft = Owned(engine, Nct4Q);
        Tcp studentTcp = scenario.StudentTcp!;
        Tcp fourU = TrackResolver.FindTcpByCode(scenario, "4U")!;
        Assert.True(engine.ConsolidationState.Consolidate(studentTcp, fourU, basic: true));
        AttendanceTestSupport.Attend(engine, "2B");

        engine.Actions.Issue(new ActionInput(aircraft.Callsign, "PO 4U", "conn-1", "XX", Baked: null));

        Assert.Equal("2B", aircraft.Track.Pointout!.Recipient.ToString());
    }

    /// <summary>
    /// A non-solo room's point-out to a position nobody works tells the instructor it is waiting for an answer — once,
    /// when it is filed — since the RPO works that position and nothing else announces the point-out.
    /// </summary>
    [Fact]
    public void PointoutToAnUnattendedPosition_AnnouncesItAwaitsAnAnswer()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = Owned(engine, Student);
        List<string> lines = CaptureTerminal(engine);

        engine.Actions.Issue(new ActionInput(aircraft.Callsign, "PO 4U", "conn-1", "XX", Baked: null));

        string announcement = Assert.Single(lines, line => line.Contains("awaits OK or UN", StringComparison.Ordinal));
        Assert.Equal($"[Pointout] 2B → 4U: {aircraft.Callsign} awaits OK or UN (nobody works 4U)", announcement);
    }

    /// <summary>
    /// The announcement is only for a position nobody works: a CRC-attended recipient's controller answers the
    /// point-out on their own display.
    /// </summary>
    [Fact]
    public void PointoutToAnAttendedPosition_AnnouncesNothing()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = Owned(engine, Student);
        AttendanceTestSupport.Attend(engine, "4U");
        List<string> lines = CaptureTerminal(engine);

        engine.Actions.Issue(new ActionInput(aircraft.Callsign, "PO 4U", "conn-1", "XX", Baked: null));

        Assert.DoesNotContain(lines, line => line.Contains("awaits OK or UN", StringComparison.Ordinal));
    }

    /// <summary>
    /// The enable gate is unchanged by the timeout: outside solo mode a room that disabled auto-accept keeps its
    /// point-outs flashing forever, the way a real STARS display does.
    /// </summary>
    [Fact]
    public void AutoAcceptDisabledOutsideSoloLeavesPointoutsPendingForever()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.Zero;
        AircraftState aircraft = Owned(engine, Student);
        aircraft.Track.Pointout = new StarsPointout(TrackResolver.FindTcpByCode(scenario, "4U")!, scenario.StudentTcp!)
        {
            InitiatedAt = scenario.ElapsedSeconds,
        };

        AiTestFixture.Tick(engine, 60);

        Assert.True(aircraft.Track.Pointout!.IsPending);
    }

    /// <summary>
    /// A point-out filed by a triggered queue block — the path into the track table a chained or conditioned command
    /// takes — announces like one filed directly: exactly one line, and only once it actually files.
    /// </summary>
    [Fact]
    public void PointoutFiledByATriggeredBlock_AnnouncesOnce()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = Owned(engine, Student);
        List<string> lines = CaptureTerminal(engine);

        engine.Actions.Issue(new ActionInput(aircraft.Callsign, "WAIT 1 PO 4U", "conn-1", "XX", Baked: null));

        Assert.DoesNotContain(lines, line => line.Contains("awaits OK or UN", StringComparison.Ordinal));

        AiTestFixture.Tick(engine, 3);

        Assert.Equal("4U", aircraft.Track.Pointout!.Recipient.ToString());
        string announcement = Assert.Single(lines, line => line.Contains("awaits OK or UN", StringComparison.Ordinal));
        Assert.Equal($"[Pointout] 2B → 4U: {aircraft.Callsign} awaits OK or UN (nobody works 4U)", announcement);
    }

    /// <summary>
    /// A point-out chained behind a flight command on one transmission announces exactly once: the compound routes its
    /// point-out unit through the same track table, not a second creation site.
    /// </summary>
    [Fact]
    public void PointoutInACompoundTransmission_AnnouncesOnce()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = Owned(engine, Student);
        List<string> lines = CaptureTerminal(engine);

        engine.Actions.Issue(new ActionInput(aircraft.Callsign, "PO 4U; FH 090", "conn-1", "XX", Baked: null));

        Assert.Equal("4U", aircraft.Track.Pointout!.Recipient.ToString());
        Assert.Single(lines, line => line.Contains("awaits OK or UN", StringComparison.Ordinal));
    }

    /// <summary>
    /// Nobody works a point-out addressed to the student's own position: the student answers it, so no instructor line.
    /// </summary>
    [Fact]
    public void PointoutToTheStudent_AnnouncesNothing()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = Owned(engine, Nct4U);
        List<string> lines = CaptureTerminal(engine);

        engine.Actions.Issue(new ActionInput(aircraft.Callsign, "PO 2B", "conn-1", "XX", Baked: null));

        Assert.Equal("2B", aircraft.Track.Pointout!.Recipient.ToString());
        Assert.DoesNotContain(lines, line => line.Contains("awaits OK or UN", StringComparison.Ordinal));
    }

    /// <summary>
    /// A solo room approves its own point-outs instead of asking an instructor, so it announces none.
    /// </summary>
    [Fact]
    public void SoloModePointout_AnnouncesNothing()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.SoloTrainingMode = true;
        AircraftState aircraft = Owned(engine, Student);
        List<string> lines = CaptureTerminal(engine);

        engine.Actions.Issue(new ActionInput(aircraft.Callsign, "PO 4U", "conn-1", "XX", Baked: null));

        Assert.Equal("4U", aircraft.Track.Pointout!.Recipient.ToString());
        Assert.DoesNotContain(lines, line => line.Contains("awaits OK or UN", StringComparison.Ordinal));
    }

    /// <summary>
    /// Re-issuing a point-out while one is pending is refused and announces nothing: one line per filed point-out.
    /// </summary>
    [Fact]
    public void ReissuedPointoutWhilePending_AnnouncesOnlyOnce()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        SimScenarioState scenario = engine.Scenario!;
        scenario.AutoAcceptDelay = TimeSpan.FromSeconds(5);
        AircraftState aircraft = Owned(engine, Student);
        List<string> lines = CaptureTerminal(engine);

        engine.Actions.Issue(new ActionInput(aircraft.Callsign, "PO 4U", "conn-1", "XX", Baked: null));
        ActionOutcome second = engine.Actions.Issue(new ActionInput(aircraft.Callsign, "PO 4U", "conn-1", "XX", Baked: null));

        Assert.False(second.Result.Success);
        Assert.Single(lines, line => line.Contains("awaits OK or UN", StringComparison.Ordinal));
    }
}
