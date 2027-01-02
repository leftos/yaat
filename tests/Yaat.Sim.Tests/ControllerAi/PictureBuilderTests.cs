using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>The picture Yaat.Sim builds for the controller core, from real departures off KOAK 30.</summary>
public class PictureBuilderTests
{
    private const string Other = "AAL9";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public PictureBuilderTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void ShuffledSnapshot_GivesTheSamePicture_AndTheSameInstructions()
    {
        if (_zoa is null)
        {
            return;
        }

        (SimulationEngine engine, AircraftState departure) = Departed();
        AircraftState other = Beside(departure);

        (IReadOnlyList<string> sortedIds, IReadOnlyList<string> sortedSaid) = Run(engine, [other, departure]);
        (IReadOnlyList<string> shuffledIds, IReadOnlyList<string> shuffledSaid) = Run(engine, [departure, other]);

        Assert.Equal([Other, LocalRulesTests.Callsign], sortedIds);
        Assert.Equal(sortedIds, shuffledIds);
        Assert.Equal(2, sortedSaid.Count);
        Assert.Equal(sortedSaid, shuffledSaid);
    }

    [Fact]
    public void ShuffledSnapshot_GivesTheSameTransfersToTheTower()
    {
        if (_zoa is null)
        {
            return;
        }

        TaxiRouteProgressTests.TaxiRun run = TaxiRouteProgressTests.MovingTaxi(_zoa);
        run.Route.HoldShortPoints.ForEach(bar => bar.IsCleared = bar.Reason == HoldShortReason.RunwayCrossing);
        AiTestFixture.TickUntil(
            run.Engine,
            AiTestFixture.Callsign,
            ac => TaxiRouteProgress.DistanceToDestinationBarFt(ac, run.Layout) <= HandToLocalRule.HandoffDistanceFt,
            900
        );
        var other = new AircraftState
        {
            Callsign = Other,
            AircraftType = "C172",
            Position = run.Aircraft.Position,
            IsOnGround = true,
            AirportId = "OAK",
            Phases = new PhaseList(),
        };
        other.Ground.Layout = run.Layout;
        other.Ground.AssignedTaxiRoute = run.Route;
        other.Phases.Add(new TaxiingPhase());
        other.Phases.CurrentPhase!.Status = PhaseStatus.Active;

        List<string> sorted = Transfers(run.Engine, [other, run.Aircraft]);
        List<string> shuffled = Transfers(run.Engine, [run.Aircraft, other]);

        Assert.Equal(2, sorted.Count);
        Assert.Equal(sorted, shuffled);
    }

    /// <summary>A taxi is asked for until it is answered, a standby being no answer, and whether or not the AI heard the pilot.</summary>
    [Theory]
    [InlineData(PilotPendingRequestKind.Taxi, false, false, PilotPendingRequestResponseState.None, AskKind.TaxiOut)]
    [InlineData(PilotPendingRequestKind.Taxi, true, false, PilotPendingRequestResponseState.None, AskKind.TaxiIn)]
    [InlineData(PilotPendingRequestKind.Taxi, false, true, PilotPendingRequestResponseState.None, AskKind.TaxiOut)]
    [InlineData(PilotPendingRequestKind.Taxi, true, false, PilotPendingRequestResponseState.Standby, AskKind.TaxiIn)]
    [InlineData(PilotPendingRequestKind.Taxi, false, false, PilotPendingRequestResponseState.Satisfied, null)]
    [InlineData(PilotPendingRequestKind.Pushback, false, false, PilotPendingRequestResponseState.None, null)]
    [InlineData(PilotPendingRequestKind.GiveWayStopped, false, false, PilotPendingRequestResponseState.None, AskKind.PastStoppedTraffic)]
    public void PendingRequest_IsTheAsk_WhileATaxiIsAskedFor(
        PilotPendingRequestKind kind,
        bool taxiIn,
        bool unheard,
        PilotPendingRequestResponseState answer,
        AskKind? expected
    )
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.PendingPilotRequest = new PilotPendingRequest
        {
            Kind = kind,
            TaxiIn = taxiIn,
            Unheard = unheard,
            ResponseState = answer,
            FirstRequestedAtSeconds = 0,
            LastPilotLine = "request",
            LastPilotLineTts = "request",
        };

        TrafficPicture picture = new RuleProbe(engine, ground).Scope([aircraft], 1000).Picture;

        Assert.Equal(expected, Assert.Single(picture.Aircraft).Ask?.Kind);
    }

    /// <summary>The ground conflict detector may stop an aircraft twice for the same other in one pass, and records it each time.</summary>
    [Fact]
    public void WaitRecordedTwice_IsOneHeldUpRow_InAPictureTheCoreAccepts()
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        AircraftState aircraft = engine.FindAircraft(AiTestFixture.Callsign)!;
        aircraft.Ground.WaitBlockersLastPass = ["SWA2", "SWA2"];
        AiRuleScope scope = new RuleProbe(engine, ground).Scope([aircraft], 1000);

        // The rule hands the whole picture to the core, which checks it.
        new HandToLocalRule().BeginPass(scope);

        Assert.Equal([new HeldUp("SWA2", HoldCause.Yields)], Assert.Single(scope.Picture.Aircraft).HeldUpBy);
    }

    /// <summary>What Ground's transfer rule issued over 40 s, with the snapshot in exactly the given order.</summary>
    private List<string> Transfers(SimulationEngine engine, IReadOnlyList<AircraftState> snapshot)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa!);
        var sink = new RecordingAiCommandSink();
        var rule = new HandToLocalRule();
        var pacing = new AiPacing(1, ground.PositionId);
        var memos = new Dictionary<string, AiAircraftMemo>(StringComparer.Ordinal);
        for (double now = 1000; now <= 1040; now++)
        {
            pacing.BeginTick();
            rule.Evaluate(
                new AiRuleScope
                {
                    Tick = InOrder(AiTestFixture.Context(engine, snapshot, [ground, tower], now, [], sink), snapshot),
                    Position = ground,
                    Jurisdiction = snapshot,
                    Memos = memos,
                    Pacing = pacing,
                }
            );
        }

        return [.. sink.Issued.Select(request => $"{request.Callsign} {request.Canonical}")];
    }

    /// <summary>The ids of the first picture, and what the rule issued over 40 s, with the snapshot in exactly the given order.</summary>
    private (IReadOnlyList<string> Ids, IReadOnlyList<string> Said) Run(SimulationEngine engine, IReadOnlyList<AircraftState> snapshot)
    {
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa!);
        AiPositionConfig approach = TestAiPositions.NorCalApproach(_zoa!);
        var sink = new RecordingAiCommandSink();
        var rule = new HandToDepartureRule();
        var pacing = new AiPacing(1, tower.PositionId);
        var memos = new Dictionary<string, AiAircraftMemo>(StringComparer.Ordinal);
        List<string>? ids = null;
        for (double now = 1000; now <= 1040; now++)
        {
            AiTickContext tick = InOrder(AiTestFixture.Context(engine, snapshot, [tower, approach], now, [], sink), snapshot);
            pacing.BeginTick();
            var scope = new AiRuleScope
            {
                Tick = tick,
                Position = tower,
                Jurisdiction = tick.View.Jurisdiction(tower),
                Memos = memos,
                Pacing = pacing,
            };
            if (ids is null)
            {
                TrafficPicture picture = PictureBuilder.Build(scope, new DeparturePosition());
                ids = [.. picture.Aircraft.Select(aircraft => aircraft.Id)];
            }

            rule.Evaluate(scope);
        }

        return (ids ?? [], [.. sink.Issued.Select(request => $"{request.Callsign} {request.Canonical}")]);
    }

    /// <summary>The tick with its snapshot in the given order, which the world view would have sorted.</summary>
    private static AiTickContext InOrder(AiTickContext tick, IReadOnlyList<AircraftState> snapshot) =>
        new()
        {
            Snapshot = snapshot,
            View = tick.View,
            Scenario = tick.Scenario,
            World = tick.World,
            Sink = tick.Sink,
            Staffing = tick.Staffing,
            Seed = tick.Seed,
            Numbers = tick.Numbers,
            ElapsedSeconds = tick.ElapsedSeconds,
            Anomalies = tick.Anomalies,
            Outcomes = tick.Outcomes,
            Weather = tick.Weather,
            ActiveConflicts = tick.ActiveConflicts,
            EramConflicts = tick.EramConflicts,
            AutoAcceptDelaySeconds = tick.AutoAcceptDelaySeconds,
            Attendance = tick.Attendance,
            ConsolidationState = tick.ConsolidationState,
            NavDb = tick.NavDb,
            LayoutFor = tick.LayoutFor,
            RunwaysFor = tick.RunwaysFor,
            RunwayInUse = tick.RunwayInUse,
            Coordination = tick.Coordination,
        };

    /// <summary>The scenario's departure, flown with no AI until it is 0.6 nm past the runway end.</summary>
    private (SimulationEngine Engine, AircraftState Departure) Departed()
    {
        SimulationEngine engine = AiTestFixture.Load(LocalRulesTests.RvSidDepartureOn30, _zoa!, 7, []);
        Assert.True(engine.SendCommand(LocalRulesTests.Callsign, "CTO").Success);
        AircraftState departure = AiTestFixture.TickUntil(
            engine,
            LocalRulesTests.Callsign,
            ac => !ac.IsOnGround && (LocalRulesTests.PastEndNm(ac) >= 0.6),
            300
        );
        return (engine, departure);
    }

    /// <summary>A second departure at the same place under the same tower plan.</summary>
    private static AircraftState Beside(AircraftState departure)
    {
        AircraftState other = AiTestFixture.Airborne(Other, departure.Position.Lat, departure.Position.Lon, departure.Altitude);
        other.TowerPlan = departure.TowerPlan;
        other.RunwayOperationCount = departure.RunwayOperationCount;
        return other;
    }
}
