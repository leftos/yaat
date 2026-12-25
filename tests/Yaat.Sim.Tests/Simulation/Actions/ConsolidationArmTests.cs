using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Actions;
using Yaat.Sim.Tests.ControllerAi;

namespace Yaat.Sim.Tests.Simulation.Actions;

/// <summary>
/// The <c>CONS</c> / <c>CONS+</c> / <c>DECON</c> arms, one body on every run kind. A basic consolidation records the
/// override; a full one also moves the sender's whole block — the sender plus every descendant nobody attends — onto the
/// receiver, transferring owned tracks and redirecting in-progress handoffs. Whether a descendant is attended is engine
/// state, so the tests set it through the recorded attendance the live room writes. Uses the real NCT hierarchy from the
/// ZOA config: <c>4U</c> is the parent of <c>4Q</c> and <c>4R</c>.
/// </summary>
public class ConsolidationArmTests
{
    private static readonly TrackOwner Student = TrackOwner.CreateStars("NCT_2B", "NCT", 2, "B");
    private static readonly TrackOwner Nct4Q = TrackOwner.CreateStars("NCT_4Q", "NCT", 4, "Q");
    private static readonly TrackOwner Nct4U = TrackOwner.CreateStars("NCT_4U", "NCT", 4, "U");

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public ConsolidationArmTests()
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
        return engine;
    }

    private static RecordedCommand Recorded(string command) => new(0, "", command, "XX", "conn-1");

    private static string TcpId(SimulationEngine engine, string code) => TrackResolver.FindTcpByCode(engine.Scenario!, code)!.Id;

    [Fact]
    public void Consolidate_Basic_Replay_RecordsTheOverride_AndLeavesTracksAlone()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        AircraftState ac = engine.FindAircraft(AiTestFixture.Callsign)!;
        ac.Track.Owner = Nct4Q;

        ActionOutcome outcome = engine.Actions.Apply(Recorded("CONS 2B 4U"), host);

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Equal("Basic consolidation: 4U → 2B", outcome.Result.Message);
        Assert.Equal(new ActionTrace(RecordedCommandKind.Consolidate, ActionScope.Global), outcome.Trace);
        ConsolidationState.ManualOverride? over = engine.ConsolidationState.GetOverride(TcpId(engine, "4U"));
        Assert.NotNull(over);
        Assert.Equal(TcpId(engine, "2B"), over!.ReceivingTcpId);
        Assert.True(over.IsBasic);
        Assert.True(ac.Track.Owner!.MatchesPosition(Nct4Q));
        Assert.Equal(1, host.ConsolidationChanges);
        Assert.Empty(engine.Scenario!.ActionLog);
    }

    [Fact]
    public void Consolidate_LegacyConRecording_RewrittenForReplay_RecordsTheOverride()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        // A pre-schema-66 tape wrote consolidation as CON, now a contact alias; its load rewrite keeps it a consolidation.
        List<RecordedAction> legacy = [Recorded("CON 2B 4U")];
        Assert.True(ConsolidationVerbCanonicalRewriter.RewriteRecordedCommands(legacy));

        ActionOutcome outcome = engine.Actions.Apply((RecordedCommand)legacy[0], new AttendanceActionHost());

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Equal(new ActionTrace(RecordedCommandKind.Consolidate, ActionScope.Global), outcome.Trace);
        Assert.Equal(TcpId(engine, "2B"), engine.ConsolidationState.GetOverride(TcpId(engine, "4U"))!.ReceivingTcpId);
    }

    [Fact]
    public void Consolidate_Full_Replay_TransfersTheBlocksTracks_AndClearsAHandoffToTheReceiver()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        AircraftState ac = engine.FindAircraft(AiTestFixture.Callsign)!;
        ac.Track.Owner = Nct4Q;
        ac.Track.HandoffPeer = Nct4U;
        ac.Track.HandoffInitiatedAt = engine.Scenario!.ElapsedSeconds;

        ActionOutcome outcome = engine.Actions.Apply(Recorded("CONS+ 2B 4U"), host);

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Equal("Full consolidation: 4U → 2B (1 track(s) transferred, 0 handoff(s) redirected)", outcome.Result.Message);
        ConsolidationState.ManualOverride? over = engine.ConsolidationState.GetOverride(TcpId(engine, "4U"));
        Assert.NotNull(over);
        Assert.False(over!.IsBasic);
        Assert.True(ac.Track.Owner!.MatchesPosition(Student));
        Assert.Null(ac.Track.HandoffPeer);
        Assert.Null(ac.Track.HandoffRedirectedBy);
        Assert.Null(ac.Track.HandoffInitiatedAt);
        Assert.Equal(1, host.ConsolidationChanges);
    }

    [Fact]
    public void Consolidate_Full_LeavesTheTracksOfAnAttendedDescendant()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        AttendanceTestSupport.Attend(engine, "4Q");
        AircraftState ac = engine.FindAircraft(AiTestFixture.Callsign)!;
        ac.Track.Owner = Nct4Q;
        ac.Track.HandoffPeer = Nct4U;

        ActionOutcome outcome = engine.Actions.Apply(Recorded("CONS+ 2B 4U"), host);

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Equal("Full consolidation: 4U → 2B (0 track(s) transferred, 1 handoff(s) redirected)", outcome.Result.Message);
        Assert.True(ac.Track.Owner!.MatchesPosition(Nct4Q));
        Assert.True(ac.Track.HandoffPeer!.MatchesPosition(Student));
        Assert.True(ac.Track.HandoffRedirectedBy!.MatchesPosition(Nct4U));
    }

    [Fact]
    public void Consolidate_Refuses_AnUnknownPosition_AndALoop()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();

        ActionOutcome unknown = engine.Actions.Apply(Recorded("CONS 2B 6Q"), host);
        ActionOutcome first = engine.Actions.Apply(Recorded("CONS 2B 4U"), host);
        ActionOutcome loop = engine.Actions.Apply(Recorded("CONS 4U 2B"), host);

        Assert.False(unknown.Result.Success);
        Assert.Equal("Unknown position: 6Q", unknown.Result.Message);
        Assert.True(first.Result.Success, first.Result.Message);
        Assert.False(loop.Result.Success);
        Assert.Equal("Circular consolidation: 2B → 4U would create a loop", loop.Result.Message);
        Assert.Null(engine.ConsolidationState.GetOverride(TcpId(engine, "2B")));
        Assert.Equal(1, host.ConsolidationChanges);
    }

    [Fact]
    public void Deconsolidate_Replay_RemovesTheOverride()
    {
        if (Engine() is not { } engine)
        {
            return;
        }

        var host = new AttendanceActionHost();
        engine.Actions.Apply(Recorded("CONS 2B 4U"), host);

        ActionOutcome outcome = engine.Actions.Apply(Recorded("DECON 4U"), host);

        Assert.True(outcome.Result.Success, outcome.Result.Message);
        Assert.Equal("Deconsolidated: 4U", outcome.Result.Message);
        Assert.Equal(new ActionTrace(RecordedCommandKind.Deconsolidate, ActionScope.Global), outcome.Trace);
        Assert.Null(engine.ConsolidationState.GetOverride(TcpId(engine, "4U")));
        Assert.Equal(2, host.ConsolidationChanges);
    }
}
