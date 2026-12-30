using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Simulation.Snapshots;
using Yaat.Sim.Tests.Authoring;
using Yaat.Sim.Tests.Simulation.Asdex;
using Yaat.Sim.Training;

namespace Yaat.Sim.Tests;

/// <summary>
/// A solo session is not graded when the student had traffic of their own and issued no command
/// (<see cref="SessionGradability"/>), staged on a real ground scenario whose parked aircraft call in.
/// </summary>
public sealed class SessionGradabilityTests
{
    private const string StudentPositionId = "01GEAMCGAZ418Q26GEPYNXWZ4A";
    private const string OtherPositionId = "01GEAS6JN7VA6A676WY55NY2DT";
    private const string AcceptedCommand = "SQ 4321";
    private const string RefusedCommand = "FH 270";
    private const int LatestCheckInSeconds = 1800;

    public SessionGradabilityTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void TrafficCheckedInAndNoCommand_IsNotGraded()
    {
        (SimulationEngine engine, _) = CheckedIn();

        SoloTrainingReportData report = Report(engine);

        Assert.True(report.NotGraded);
        Assert.Equal("N/A", report.Grade);
    }

    [Fact]
    public void NoTrafficYet_IsGraded()
    {
        SimulationEngine engine = Load();
        engine.TickOneSecond();

        Assert.DoesNotContain(engine.World.GetSnapshot(), ac => ac.HasMadeInitialContact);
        AssertGraded(engine);
    }

    [Fact]
    public void RpoRoom_IsGraded()
    {
        (SimulationEngine engine, _) = CheckedIn();

        Assert.False(Report(engine, soloTrainingMode: false).NotGraded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public void OneAcceptedCommand_IsGraded(bool? issuedByStudent)
    {
        (SimulationEngine engine, string callsign) = CheckedIn();

        AssertAccepted(Issue(engine, callsign, AcceptedCommand, issuedByStudent));

        AssertGraded(engine);
    }

    [Fact]
    public void OnlyRefusedCommands_IsNotGraded()
    {
        (SimulationEngine engine, string callsign) = CheckedIn();

        Assert.False(Issue(engine, callsign, RefusedCommand, issuedByStudent: true).Success);
        Assert.False(Issue(engine, callsign, "ACCEPT", issuedByStudent: true).Success);

        Assert.True(Report(engine).NotGraded);
    }

    [Fact]
    public void OnlyAnotherPersonsCommands_IsNotGraded()
    {
        (SimulationEngine engine, string callsign) = CheckedIn();

        AssertAccepted(Issue(engine, callsign, AcceptedCommand, issuedByStudent: false));
        AssertAccepted(Issue(engine, callsign, "TRACK", issuedByStudent: false));

        Assert.True(Report(engine).NotGraded);
    }

    [Fact]
    public void OnlyAnAiPositionsCommands_IsNotGraded()
    {
        (SimulationEngine engine, string callsign) = CheckedIn();
        string ai = AiConnectionId.Format(OtherPositionId);

        AssertAccepted(Issue(engine, new ActionInput(callsign, AcceptedCommand, ai, Initials: "AI", Baked: null)));
        AssertAccepted(Issue(engine, new ActionInput(callsign, "TRACK", ai, Initials: "AI", Baked: null)));

        Assert.True(Report(engine).NotGraded);
    }

    [Fact]
    public void OnlySayAgain_IsNotGraded()
    {
        (SimulationEngine engine, string callsign) = CheckedIn();

        AssertAccepted(Issue(engine, callsign, CommandDescriber.DescribeCommand(new SayAgainCommand(CallsignOnly: false)), issuedByStudent: true));

        Assert.True(Report(engine).NotGraded);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EramHandoffEntry_CountsOnlyForTheStudentsPosition(bool byStudent)
    {
        (SimulationEngine engine, string callsign) = CheckedIn();
        SimScenarioState scenario = engine.Scenario!;
        TrackOwner center = TrackResolver.ResolveTcpToOwner(scenario, "OAK_16_CTR", facilityHint: null)!;
        engine.FindAircraft(callsign)!.Track.Owner = center;
        if (byStudent)
        {
            scenario.StudentPosition = center;
        }

        var entry = new RecordedEramEntry(
            scenario.ElapsedSeconds,
            callsign,
            "HANDOFF C44",
            TrackResolver.AsPrefixCode(center),
            SweptLat: null,
            SweptLon: null,
            SweptTrackDeg: null,
            SweptSimSeconds: null,
            EramEntrySource.Crc
        );
        AssertAccepted(engine.Actions.IssueDerived(entry));

        Assert.Equal(!byStudent, Report(engine).NotGraded);
    }

    [Fact]
    public void RestoredFromASnapshot_KeepsTheAnswerOfItsSecond()
    {
        (SimulationEngine engine, string callsign) = CheckedIn();
        StateSnapshotDto before = engine.CaptureSnapshot();
        AssertAccepted(Issue(engine, callsign, AcceptedCommand, issuedByStudent: true));
        StateSnapshotDto after = engine.CaptureSnapshot();

        engine.RestoreFromSnapshot(before);
        Assert.True(Report(engine).NotGraded);

        engine.RestoreFromSnapshot(after);
        engine.TickOneSecond();
        AssertGraded(engine);
    }

    [Fact]
    public void RestoredFromASnapshotThatPredatesTheLatches_IsGraded()
    {
        (SimulationEngine engine, _) = CheckedIn();
        StateSnapshotDto snapshot = engine.CaptureSnapshot();
        snapshot.Scenario.Gradability = null;

        engine.RestoreFromSnapshot(snapshot);
        engine.TickOneSecond();

        AssertGraded(engine);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RewoundAndPlayedAgain_GivesTheSameAnswer(bool withCommand)
    {
        (SimulationEngine engine, string callsign) = CheckedIn();
        if (withCommand)
        {
            AssertAccepted(Issue(engine, callsign, AcceptedCommand, issuedByStudent: true));
        }

        engine.TickOneSecond();
        int played = (int)engine.Scenario!.ElapsedSeconds;
        bool live = Report(engine).NotGraded;
        List<RecordedAction> actions = [.. engine.Scenario.ActionLog];

        SimulationEngine replayed = Load();
        replayed.ReplayRange(0, played, actions);

        Assert.Equal(!withCommand, live);
        Assert.True(replayed.SoloTrainingEvaluator.Gradability.StudentHadTraffic);
        Assert.Equal(live, Report(replayed).NotGraded);
    }

    public enum ActionKind
    {
        PilotCommand,
        AcceptHandoff,
        Reposition,
        EramEntry,
    }

    public enum Acting
    {
        Student,
        SameTcpOtherCallsign,
        Other,
    }

    /// <summary>Who issued what, as whom, and whether it counts; the ERAM entries carry no verdict on their issuer.</summary>
    public static TheoryData<ActionKind, bool?, Acting, bool> Cases =>
        new()
        {
            { ActionKind.PilotCommand, true, Acting.Student, true },
            { ActionKind.PilotCommand, true, Acting.SameTcpOtherCallsign, true },
            { ActionKind.PilotCommand, true, Acting.Other, true },
            { ActionKind.PilotCommand, false, Acting.Student, false },
            { ActionKind.PilotCommand, false, Acting.SameTcpOtherCallsign, false },
            { ActionKind.PilotCommand, false, Acting.Other, false },
            { ActionKind.PilotCommand, null, Acting.Student, true },
            { ActionKind.PilotCommand, null, Acting.SameTcpOtherCallsign, true },
            { ActionKind.PilotCommand, null, Acting.Other, true },
            { ActionKind.AcceptHandoff, true, Acting.Student, true },
            { ActionKind.AcceptHandoff, true, Acting.SameTcpOtherCallsign, true },
            { ActionKind.AcceptHandoff, true, Acting.Other, true },
            { ActionKind.AcceptHandoff, false, Acting.Student, false },
            { ActionKind.AcceptHandoff, false, Acting.SameTcpOtherCallsign, false },
            { ActionKind.AcceptHandoff, false, Acting.Other, false },
            { ActionKind.AcceptHandoff, null, Acting.Student, true },
            { ActionKind.AcceptHandoff, null, Acting.SameTcpOtherCallsign, false },
            { ActionKind.AcceptHandoff, null, Acting.Other, false },
            { ActionKind.Reposition, true, Acting.Student, true },
            { ActionKind.Reposition, true, Acting.SameTcpOtherCallsign, true },
            { ActionKind.Reposition, true, Acting.Other, true },
            { ActionKind.Reposition, false, Acting.Student, false },
            { ActionKind.Reposition, false, Acting.SameTcpOtherCallsign, false },
            { ActionKind.Reposition, false, Acting.Other, false },
            { ActionKind.Reposition, null, Acting.Student, true },
            { ActionKind.Reposition, null, Acting.SameTcpOtherCallsign, false },
            { ActionKind.Reposition, null, Acting.Other, false },
            { ActionKind.EramEntry, null, Acting.Student, true },
            { ActionKind.EramEntry, null, Acting.SameTcpOtherCallsign, false },
            { ActionKind.EramEntry, null, Acting.Other, false },
        };

    [Theory]
    [MemberData(nameof(Cases))]
    public void GivenInSoloMode_CountsWhenItIsTheStudents(ActionKind kind, bool? issuedByStudent, Acting acting, bool counts) =>
        AssertCounts(soloWhenGiven: true, kind, issuedByStudent, acting, counts);

    [Theory]
    [MemberData(nameof(Cases))]
    public void GivenOutsideSoloMode_CountsWhenItIsTheStudents(ActionKind kind, bool? issuedByStudent, Acting acting, bool counts) =>
        AssertCounts(soloWhenGiven: false, kind, issuedByStudent, acting, counts);

    [Fact]
    public void CommandBeforeSoloIsTurnedOn_IsGradedOnceTrafficCalls()
    {
        SimulationEngine engine = Load();
        engine.Scenario!.SoloTrainingMode = false;
        AssertAccepted(Issue(engine, engine.World.GetSnapshot()[0].Callsign, AcceptedCommand, issuedByStudent: null));
        engine.Scenario.SoloTrainingMode = true;

        TickUntilCheckIn(engine);

        Assert.True(engine.SoloTrainingEvaluator.Gradability.StudentHadTraffic);
        AssertGraded(engine);
    }

    [Fact]
    public void CommandGivenOutsideSolo_IsKeptByASnapshotTakenThere()
    {
        SimulationEngine engine = Load();
        engine.Scenario!.SoloTrainingMode = false;
        Assert.Null(engine.CaptureSnapshot().Scenario.Gradability);
        AssertAccepted(Issue(engine, engine.World.GetSnapshot()[0].Callsign, AcceptedCommand, issuedByStudent: null));

        StateSnapshotDto snapshot = engine.CaptureSnapshot();
        engine.RestoreFromSnapshot(snapshot);

        Assert.True(snapshot.Scenario.Gradability?.StudentIssuedCommand);
        Assert.True(engine.SoloTrainingEvaluator.Gradability.StudentIssuedCommand);
    }

    private static void AssertCounts(bool soloWhenGiven, ActionKind kind, bool? issuedByStudent, Acting acting, bool counts)
    {
        (SimulationEngine engine, string callsign) = CheckedIn();
        engine.Scenario!.SoloTrainingMode = soloWhenGiven;
        AssertAccepted(Give(engine, callsign, kind, issuedByStudent, ActingPosition(acting)));
        engine.Scenario.SoloTrainingMode = true;

        Assert.Equal(!counts, Report(engine).NotGraded);
    }

    private static CommandResult Give(SimulationEngine engine, string callsign, ActionKind kind, bool? issuedByStudent, TrackOwner acting)
    {
        AircraftTrack track = engine.FindAircraft(callsign)!.Track;
        string code = $"{acting.Callsign}@{TrackResolver.AsPrefixCode(acting)}";
        if (kind == ActionKind.EramEntry)
        {
            double now = engine.Scenario!.ElapsedSeconds;
            return engine.Actions.IssueDerived(new RecordedEramEntry(now, callsign, "TRACK", code, null, null, null, null, EramEntrySource.Crc));
        }

        // As a CRC session sends it: the acting position in the text, by a code that names it alone.
        track.Owner = (kind == ActionKind.Reposition) ? acting : TrackOwner.CreateEram("OAK_16_CTR", "ZOA", "16");
        track.HandoffPeer = (kind == ActionKind.AcceptHandoff) ? acting : null;
        string text = kind switch
        {
            ActionKind.PilotCommand => AcceptedCommand,
            ActionKind.AcceptHandoff => "ACCEPT",
            _ => $"RPOSLOC {callsign} 37.7 -122.2",
        };
        return Issue(
            engine,
            new ActionInput(callsign, $"AS {code} {text}", ConnectionId: "", Initials: "CRC", Baked: null) { IssuedByStudent = issuedByStudent }
        );
    }

    /// <summary>The student's position, the tower that shares its TCP, or an approach position.</summary>
    private static TrackOwner ActingPosition(Acting acting)
    {
        TrackOwner student = Position(StudentPositionId);
        return acting switch
        {
            Acting.Student => student,
            Acting.SameTcpOtherCallsign => ZoaArtccConfig
                .Full.FindPositionsByCallsign("OAK_TWR")
                .Select(p => Position(p.Id))
                .First(p => (p.MatchesPosition(student)) && (!p.IsSamePositionByCallsign(student))),
            _ => Position(OtherPositionId),
        };
    }

    private static TrackOwner Position(string positionId) => ZoaArtccConfig.Full.ResolvePosition(positionId)!;

    private static SimulationEngine Load()
    {
        var engine = new SimulationEngine(new TestAirportGroundData(), PushPlanStore.CreateShipped());
        engine.LoadScenario(
            TrainingFixtures.Read(TrainingFixtures.IdA),
            42,
            MagneticDeclination.EvaluationDateUtc,
            scenario =>
            {
                scenario.ArtccConfig = ZoaArtccConfig.Full;
                scenario.SoloTrainingMode = true;
                scenario.StudentPosition = Position(StudentPositionId);
                scenario.StudentPositionType = "GND";
            }
        );
        return engine;
    }

    /// <summary>The scenario ticked until the first aircraft calls the student, and that aircraft.</summary>
    private static (SimulationEngine Engine, string Callsign) CheckedIn()
    {
        SimulationEngine engine = Load();
        return (engine, TickUntilCheckIn(engine));
    }

    private static string TickUntilCheckIn(SimulationEngine engine)
    {
        for (int second = 0; second < LatestCheckInSeconds; second++)
        {
            engine.TickOneSecond();
            if (engine.World.GetSnapshot().Find(ac => ac.HasMadeInitialContact) is { } caller)
            {
                engine.TickOneSecond();
                return caller.Callsign;
            }
        }

        throw new InvalidOperationException($"No aircraft called within {LatestCheckInSeconds} s.");
    }

    private static CommandResult Issue(SimulationEngine engine, ActionInput input) => engine.Actions.Issue(input).Result;

    private static CommandResult Issue(SimulationEngine engine, string callsign, string command, bool? issuedByStudent) =>
        Issue(
            engine,
            new ActionInput(callsign, command, SimulationEngine.LocalConnectionId, Initials: "", Baked: null) { IssuedByStudent = issuedByStudent }
        );

    private static void AssertAccepted(CommandResult result) => Assert.True(result.Success, result.Message);

    private static void AssertGraded(SimulationEngine engine)
    {
        SoloTrainingReportData report = Report(engine);
        Assert.False(report.NotGraded);
        Assert.NotEqual("N/A", report.Grade);
    }

    private static SoloTrainingReportData Report(SimulationEngine engine) => Report(engine, soloTrainingMode: true);

    private static SoloTrainingReportData Report(SimulationEngine engine, bool soloTrainingMode) =>
        engine.SoloTrainingEvaluator.BuildReport(
            soloTrainingMode,
            engine.Scenario!.ElapsedSeconds,
            new ApproachReportData([], [], engine.Scenario.ElapsedSeconds, "N/A"),
            AircraftDebriefContext.Empty
        );
}
