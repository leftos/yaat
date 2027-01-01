using Xunit;
using Yaat.ControllerAi;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.Data.Airport;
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

        memos.SettleOutcomes(Context(Engine(), [], 1, [new AiCommandOutcome(foreign, ReportKind.Carried, null)]));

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

        memos.SettleOutcomes(Context(Engine(), [], 1, [new AiCommandOutcome(copy, ReportKind.Carried, null)]));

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

        memos.SettleOutcomes(Context(Engine(), [], 1, [new AiCommandOutcome(other, ReportKind.Carried, null)]));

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

        memos.SettleOutcomes(Context(Engine(), [], now, [new AiCommandOutcome(issued, ReportKind.Refused, "refused")]));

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

    /// <summary>What the route check is told of an issued taxi is what the memo holds: set, installed, refused and set again.</summary>
    [Fact]
    public void IssuedTaxi_IsSeenByTheRouteCheck_UntilItIsInstalledOrRefused()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = Engine();
        AirportGroundLayout layout = engine.ResolveGroundLayout(engine.FindAircraft(AiTestFixture.Callsign)!)!;
        TaxiRoute issued = RouterRoutes.StandToRunway(layout);
        LatLon start = issued.Segments[0].Edge.FromNode.Position;
        LatLon end = issued.Segments[^1].Edge.ToNode.Position;
        AircraftState asker = GroundRuleHarness.HoldingOnTheTaxiway(engine, layout, "N1", end, start);
        AircraftState other = GroundRuleHarness.HoldingOnTheTaxiway(engine, layout, "N2", start, end);
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        var probe = new RuleProbe(engine, ground);
        const double now = 100;
        AiAircraftMemo memo = probe.Scope([asker, other], now).MemoFor(other);
        var request = new AiCommandRequest(1, ground, other.Callsign, Canonical, new AiIntent("probe", "memo test"), null);
        memo.MarkIssued(request, now, 15);
        Assert.Null(Seen());

        memo.IssuedTaxi = new IssuedTaxi(issued, TaxiDestination.ToRunway("28R"), now, null, null);
        Assert.Same(issued, Seen());

        memo.ForgetInstalledTaxi(other);
        Assert.Same(issued, memo.IssuedTaxi?.Route);
        Assert.Same(issued, Seen());

        other.Ground.AssignedTaxiRoute = new TaxiRoute { Segments = [.. issued.Segments], HoldShortPoints = [] };
        memo.ForgetInstalledTaxi(other);
        Assert.Null(memo.IssuedTaxi);
        other.Ground.AssignedTaxiRoute = null;
        Assert.Null(Seen());

        memo.IssuedTaxi = new IssuedTaxi(issued, TaxiDestination.ToRunway("28R"), now, null, null);
        Assert.Same(issued, Seen());
        memo.ForgetRefused(request.Number);
        Assert.Null(memo.IssuedTaxi);
        Assert.Null(Seen());

        TaxiRoute? Seen() => Assert.Single(TaxiRouteConflicts.TrafficFor(probe.Scope([asker, other], now), asker, layout)).Route;
    }

    [Fact]
    public void IssuedTaxi_SetWithoutAGroundLayout_Throws_AndKeepsWhatItHeld()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = Engine();
        AirportGroundLayout layout = engine.ResolveGroundLayout(engine.FindAircraft(AiTestFixture.Callsign)!)!;
        TaxiRoute issued = RouterRoutes.StandToRunway(layout);
        LatLon start = issued.Segments[0].Edge.FromNode.Position;
        LatLon end = issued.Segments[^1].Edge.ToNode.Position;
        AircraftState asker = GroundRuleHarness.HoldingOnTheTaxiway(engine, layout, "N1", end, start);
        AircraftState other = GroundRuleHarness.HoldingOnTheTaxiway(engine, layout, "N2", start, end);
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        var probe = new RuleProbe(engine, ground);
        const double now = 100;
        AiAircraftMemo memo = probe.Scope([asker, other], now).MemoFor(other);
        memo.MarkIssued(new AiCommandRequest(1, ground, other.Callsign, Canonical, new AiIntent("probe", "memo test"), null), now, 15);
        var held = new IssuedTaxi(issued, TaxiDestination.ToRunway("28R"), now, null, null);
        memo.IssuedTaxi = held;
        memo.GroundLayout = null;
        var replacement = new TaxiRoute { Segments = [.. issued.Segments], HoldShortPoints = [] };

        Assert.Throws<InvalidOperationException>(() =>
            memo.IssuedTaxi = new IssuedTaxi(replacement, TaxiDestination.ToRunway("30"), now + 1, null, null)
        );

        Assert.Same(held, memo.IssuedTaxi);
        Assert.Same(issued, Assert.Single(TaxiRouteConflicts.TrafficFor(probe.Scope([asker, other], now), asker, layout)).Route);
    }

    /// <summary>
    /// An earlier command refused at the end of its delay leaves the taxi issued since; that taxi's own refusal forgets it, though a
    /// standby was the last command by then.
    /// </summary>
    [Fact]
    public void RefusalOfAnOlderNumber_KeepsTheNewerTaxi()
    {
        Assert.SkipWhen(_zoa is null, "ZOA config not available");
        SimulationEngine engine = Engine();
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        var memos = new AircraftMemos(ground);
        AirportGroundLayout layout = engine.ResolveGroundLayout(engine.FindAircraft(AiTestFixture.Callsign)!)!;
        var memo = new AiAircraftMemo { GroundLayout = layout };
        memos.ByCallsign[AiTestFixture.Callsign] = memo;
        AiCommandRequest older = Accept(1, "HP");
        AiCommandRequest taxi = Accept(2, Canonical);
        var issued = new IssuedTaxi(RouterRoutes.StandToRunway(layout), TaxiDestination.ToRunway("28R"), 2, null, null);
        memo.IssuedTaxi = issued;
        Accept(3, "STBY");

        Report(older, ReportKind.Refused);
        Assert.Same(issued, memo.IssuedTaxi);

        Report(taxi, ReportKind.Refused);
        Assert.Null(memo.IssuedTaxi);
        Assert.Equal(2, memo.Rejections);

        AiCommandRequest Accept(long number, string canonical)
        {
            var request = new AiCommandRequest(number, ground, AiTestFixture.Callsign, canonical, new AiIntent("probe", "memo test"), null);
            memo.MarkIssued(request, number, 15);
            Report(request, ReportKind.Accepted);
            return request;
        }

        void Report(AiCommandRequest request, ReportKind kind) =>
            memos.SettleOutcomes(Context(engine, [], 5, [new AiCommandOutcome(request, kind, null)]));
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
