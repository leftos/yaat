using Xunit;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>A brain's per-aircraft memos: pruning departed aircraft, and settling outcomes and effect deadlines.</summary>
public class AircraftMemosTests
{
    private const string Canonical = "TAXIAUTO 28R";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public AircraftMemosTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void Outcome_OfAnotherPosition_IsIgnored()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        var memos = new AircraftMemos(ground);
        AiCommandRequest issued = Issue(memos, ground, AiTestFixture.Callsign);
        AiCommandRequest foreign = issued with { From = TestAiPositions.OakTower(_zoa) };

        memos.SettleOutcomes(Context(Engine(), [], 1, [new AiCommandOutcome(foreign, true, null)]));

        Assert.Same(issued, memos.ByCallsign[AiTestFixture.Callsign].InFlight);
    }

    [Fact]
    public void Outcome_WithTheSameNumber_CompletesTheMemo_WithoutTheSameReference()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        var memos = new AircraftMemos(ground);
        AiCommandRequest issued = Issue(memos, ground, AiTestFixture.Callsign);
        AiCommandRequest copy = issued with { };
        Assert.NotSame(issued, copy);

        memos.SettleOutcomes(Context(Engine(), [], 1, [new AiCommandOutcome(copy, true, null)]));

        Assert.Null(memos.ByCallsign[AiTestFixture.Callsign].InFlight);
        Assert.Equal(0, memos.ByCallsign[AiTestFixture.Callsign].Rejections);
    }

    [Fact]
    public void Outcome_WithAnotherNumber_LeavesTheCommandInFlight()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        var memos = new AircraftMemos(ground);
        AiCommandRequest issued = Issue(memos, ground, AiTestFixture.Callsign);
        AiCommandRequest other = issued with { Number = issued.Number + 1 };

        memos.SettleOutcomes(Context(Engine(), [], 1, [new AiCommandOutcome(other, true, null)]));

        Assert.Same(issued, memos.ByCallsign[AiTestFixture.Callsign].InFlight);
    }

    [Fact]
    public void RefusedOutcome_BacksOff()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        var memos = new AircraftMemos(ground);
        AiCommandRequest issued = Issue(memos, ground, AiTestFixture.Callsign);
        const double now = 5;

        memos.SettleOutcomes(Context(Engine(), [], now, [new AiCommandOutcome(issued, false, "refused")]));

        Assert.Null(memos.ByCallsign[AiTestFixture.Callsign].InFlight);
        Assert.Equal(now + 10, memos.ByCallsign[AiTestFixture.Callsign].NextAttemptAtSeconds);
    }

    [Fact]
    public void CommandPastItsDeadline_RecordsOneAnomaly_AndCompletesAsAFailure()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        var memos = new AircraftMemos(ground);
        Issue(memos, ground, AiTestFixture.Callsign);
        SimulationEngine engine = Engine();

        memos.SettleOutcomes(Context(engine, [], 16, []));
        memos.SettleOutcomes(Context(engine, [], 17, []));

        AiAnomalyEvent anomaly = Assert.Single(engine.Scenario!.AiAnomalies.Drain());
        Assert.Equal(AiAnomalyKind.CommandRejected, anomaly.Kind);
        Assert.Equal(ground.PositionId, anomaly.PositionId);
        Assert.Equal(AiTestFixture.Callsign, anomaly.SubjectKey);
        Assert.Equal($"{Canonical}: no outcome by the effect deadline (probe)", anomaly.Detail);
        Assert.Null(memos.ByCallsign[AiTestFixture.Callsign].InFlight);
        Assert.Equal(1, memos.ByCallsign[AiTestFixture.Callsign].Rejections);
    }

    [Fact]
    public void OverdueCommands_AreRecordedInCallsignOrder()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        var memos = new AircraftMemos(ground);
        Issue(memos, ground, "N2");
        Issue(memos, ground, "N1");
        SimulationEngine engine = Engine();

        memos.SettleOutcomes(Context(engine, [], 16, []));

        Assert.Equal(["N1", "N2"], engine.Scenario!.AiAnomalies.Drain().Select(a => a.SubjectKey));
    }

    [Fact]
    public void KeepPresent_DropsADepartedAircraftsMemo()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        var memos = new AircraftMemos(ground);
        Issue(memos, ground, "N1");
        Issue(memos, ground, "N2");
        AircraftState staying = AiTestFixture.Airborne("N1", 37.72, -122.22, 1500);

        IReadOnlySet<string> present = memos.KeepPresent(Context(Engine(), [staying], 1, []));

        Assert.Equal(["N1"], present);
        Assert.Equal(["N1"], memos.ByCallsign.Keys);
    }

    private static AiCommandRequest Issue(AircraftMemos memos, AiPositionConfig position, string callsign)
    {
        var request = new AiCommandRequest(memos.ByCallsign.Count + 1, position, callsign, Canonical, new AiIntent("probe", "memo test"), null);
        var memo = new AiAircraftMemo();
        memo.MarkIssued(request, 0, 15);
        memos.ByCallsign[callsign] = memo;
        return request;
    }

    private SimulationEngine Engine() => AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, []);

    private static AiTickContext Context(
        SimulationEngine engine,
        IReadOnlyList<AircraftState> aircraft,
        double now,
        IReadOnlyList<AiCommandOutcome> outcomes
    )
    {
        AiTickContext built = AiTestFixture.Context(engine, aircraft, [], now, [], new RecordingAiCommandSink());
        return new AiTickContext
        {
            Snapshot = built.Snapshot,
            View = built.View,
            Scenario = built.Scenario,
            World = built.World,
            Sink = built.Sink,
            Staffing = built.Staffing,
            Seed = built.Seed,
            Numbers = built.Numbers,
            ElapsedSeconds = built.ElapsedSeconds,
            Anomalies = built.Anomalies,
            Outcomes = outcomes,
            Weather = built.Weather,
            ActiveConflicts = built.ActiveConflicts,
            EramConflicts = built.EramConflicts,
            AutoAcceptDelaySeconds = built.AutoAcceptDelaySeconds,
            Attendance = built.Attendance,
            ConsolidationState = built.ConsolidationState,
            NavDb = built.NavDb,
            LayoutFor = built.LayoutFor,
            RunwaysFor = built.RunwaysFor,
            RunwayInUse = built.RunwayInUse,
            Coordination = built.Coordination,
        };
    }
}
