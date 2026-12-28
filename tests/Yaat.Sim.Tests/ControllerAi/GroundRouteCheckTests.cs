using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The taxi rules' route check at OAK, runway 30 in use: a taxi that would meet another aircraft head-on is rerouted or stands by,
/// never issued.
/// </summary>
public class GroundRouteCheckTests
{
    private const string Departure = "SWA200";
    private const string Arrival = "SWA100";

    /// <summary>Seconds of evaluations: past every think time and transmission gap several times over.</summary>
    private const int EvaluationSeconds = 40;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public GroundRouteCheckTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void TaxiOut_AgainstAnArrivalOnU_StandsBy_ThenTaxies()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now);
        AircraftState arrival = At(stage, Arrival, ("W", "B"), ("U", "W"));
        Taxi(stage, arrival, "TAXI W U TE @29");
        stage.Probe.World.AddRange([departure, arrival]);
        AssertAutoDrivesU(stage, departure, TaxiDestination.ToRunway("30"));

        var rule = new AnswerTaxiOutRule();
        Evaluate(stage, rule, 0);
        Assert.Equal("STBY traffic SWA taxiing southeast on W", Assert.Single(stage.Probe.Sink.Issued).Canonical);

        stage.Probe.World.Remove(arrival);
        Evaluate(stage, rule, EvaluationSeconds);
        Assert.Equal(2, stage.Probe.Sink.Issued.Count);
        Assert.Equal("TAXIAUTO 30", stage.Probe.Sink.Issued[1].Canonical);
    }

    [Fact]
    public void TaxiIn_AgainstADepartureOnU_IsReroutedOverV()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState arrival = At(stage, Arrival, ("W", "W5"), ("W", "B"));
        TaxiInRequested(arrival, "29", stage.Now);
        AircraftState departure = DepartureAtTS1(stage);
        Taxi(stage, departure, "TAXI T U W W1 30");
        stage.Probe.World.AddRange([arrival, departure]);
        AssertAutoDrivesU(stage, arrival, TaxiDestination.ToParking("29"));

        Evaluate(stage, new AnswerTaxiInRule(), 0);
        AiCommandRequest issued = Assert.Single(stage.Probe.Sink.Issued);
        Assert.Equal("TAXI W V T TE @29", issued.Canonical);
        Assert.Contains(Departure, issued.Intent.Rationale, StringComparison.Ordinal);
        Assert.Equal(GroundIntent.TaxiInIssued, stage.Probe.Memos[Arrival].Intent);
    }

    [Fact]
    public void TaxiOut_SeesTheClearanceIssuedTheTickBefore()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState arrival = At(stage, Arrival, ("W", "W5"), ("W", "B"));
        TaxiInRequested(arrival, "29", stage.Now);
        AircraftState departure = DepartureAtTS1(stage);
        stage.Probe.World.AddRange([arrival, departure]);

        Evaluate(stage, new AnswerTaxiInRule(), 0);
        Assert.Equal("TAXIAUTO @29", Assert.Single(stage.Probe.Sink.Issued).Canonical);
        Assert.Null(arrival.Ground.AssignedTaxiRoute);
        IssuedTaxi issuedTaxi = Assert.IsType<IssuedTaxi>(stage.Probe.Memos[Arrival].IssuedTaxi);
        Assert.Contains("U", TaxiRouteFormatter.CleanTaxiwaySequence(issuedTaxi.Route));

        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now + 5);
        Evaluate(stage, new AnswerTaxiOutRule(), EvaluationSeconds);
        AiCommandRequest answer = Assert.Single(stage.Probe.Sink.Issued, issued => issued.Callsign == Departure);
        Assert.True(IsStandby(answer.Canonical), answer.Canonical);
    }

    [Fact]
    public void TaxiOut_ParkedAircraftOnTheRamp_IsNoConflict()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now);
        AircraftState parked = ParkedOn15(stage);
        stage.Probe.World.AddRange([departure, parked]);

        Evaluate(stage, new AnswerTaxiOutRule(), 0);
        Assert.Equal("TAXIAUTO 30", Assert.Single(stage.Probe.Sink.Issued).Canonical);
    }

    /// <summary>
    /// A departure at T/S1 asks for runway 30 while an arrival bound for S9 has come down T to it and stopped for it: each waits on
    /// the other. Both get where they are going.
    /// </summary>
    [Fact]
    public void TaxiOut_TheTaxierHasStoppedForTheAsker_BothGetThere()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AircraftState arrival = At(stage, Arrival, ("U", "T"), ("T", "S"));
        Taxi(stage, arrival, "TAXIAUTO @S9");
        AiTestFixture.TickUntil(stage.Engine, Arrival, aircraft => aircraft.Ground.AutoYieldTarget == Departure, HangGuardSeconds);
        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Engine.Scenario!.ElapsedSeconds);

        GroundBrainRun run = RunUntilBothArrive(stage, departure, arrival);
        AiCommandRequest taxi = Assert.Single(run.Sink.Issued, IsMove);
        Assert.Contains("circle of waits", taxi.Intent.Rationale, StringComparison.Ordinal);
    }

    /// <summary>
    /// Two aircraft stopped nose to nose on T, the departure asking for runway 30 and the arrival for S9, each on the other's way:
    /// both get where they are going, and neither's issued taxi is remembered once it drives it.
    /// </summary>
    [Fact]
    public void TaxiOutAndIn_TwoFacingEachOtherOnT_BothGetThere()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AircraftState arrival = At(stage, Arrival, ("T", "S"), ("T", "S1"));
        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now);
        TaxiInRequested(arrival, "S9", stage.Now + 1);

        GroundBrainRun run = RunUntilBothArrive(stage, departure, arrival);
        Assert.Null(run.Memos[Departure].IssuedTaxi);
        Assert.Null(run.Memos[Arrival].IssuedTaxi);
    }

    /// <summary>
    /// At SFO M1 is the way into the Terminal 1 ramp and M2 the way out. An arrival whose way in is head-on with an aircraft taxiing
    /// out on M1 stands by; it is never sent in on M2.
    /// </summary>
    [Fact]
    public void TaxiIn_AgainstAnAircraftComingOutOnM1_IsNeverSentInOnM2()
    {
        if (_zoa is null)
        {
            return;
        }

        (Stage stage, _) = SfoHeadOnOnM1();

        Evaluate(stage, new AnswerTaxiInRule(), 0);
        string answer = Assert.Single(stage.Probe.Sink.Issued).Canonical;
        Assert.True(IsStandby(answer), answer);
    }

    [Fact]
    public void TaxiOut_TheArrivalOnUGivesWayToTheAsker_Taxies()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now);
        AircraftState arrival = At(stage, Arrival, ("W", "B"), ("U", "W"));
        Taxi(stage, arrival, "TAXI W U TE @29");
        Taxi(stage, arrival, "GIVEWAY SWA200");
        stage.Probe.World.AddRange([departure, arrival]);

        Evaluate(stage, new AnswerTaxiOutRule(), 0);
        Assert.Equal("TAXIAUTO 30", Assert.Single(stage.Probe.Sink.Issued).Canonical);
    }

    [Fact]
    public void TaxiOut_TheArrivalNoseToNoseGivesWayToTheAsker_IsIssuedAMove()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now);
        AircraftState arrival = At(stage, Arrival, ("T", "S"), ("T", "S1"));
        Taxi(stage, arrival, "TAXIAUTO @S9");
        Taxi(stage, arrival, "GIVEWAY SWA200");
        stage.Probe.World.AddRange([departure, arrival]);

        Evaluate(stage, new AnswerTaxiOutRule(), 0);
        AiCommandRequest issued = Assert.Single(stage.Probe.Sink.Issued);
        Assert.True(IsMove(issued), $"{issued.Canonical} ({issued.Intent.Rationale})");
    }

    [Fact]
    public void Reach_FollowsAGiveWayHold()
    {
        var waiter = new AircraftState { Callsign = Arrival, AircraftType = "B738" };
        waiter.Ground.Hold = HoldDirective.GiveWay(Departure);

        Assert.Contains(Departure, new GroundWaitGraph().Reach(new HashSet<string>(StringComparer.Ordinal) { Arrival }, [waiter]));
    }

    [Fact]
    public void Reach_FollowsADeferredGiveWay()
    {
        var waiter = new AircraftState { Callsign = Arrival, AircraftType = "B738" };
        waiter.DeferredDispatches.Add(new DeferredDispatch(new CompoundCommand([]), Departure));

        Assert.Contains(Departure, new GroundWaitGraph().Reach(new HashSet<string>(StringComparer.Ordinal) { Arrival }, [waiter]));
    }

    [Fact]
    public void TaxiIn_HeadOnWithAnAircraftWaitingOnTheAsker_OpensAnAnomalyUntilTheTaxiIsIssued()
    {
        if (_zoa is null)
        {
            return;
        }

        (Stage stage, AircraftState outbound) = SfoHeadOnOnM1();
        stage.Probe.Waits.Set("test", Departure, Arrival);
        var rule = new AnswerTaxiInRule();
        var watchdog = new UnansweredPilotRequestRule();

        Evaluate(stage, rule, 0);
        Assert.True(IsStandby(Assert.Single(stage.Probe.Sink.Issued).Canonical));
        AiAnomalyEvent opened = Assert.Single(stage.Engine.Scenario!.AiAnomalies.Drain(), IsUnanswered);
        Assert.Equal(AiAnomalyEventKind.Opened, opened.Event);
        Assert.Contains(Departure, opened.Detail, StringComparison.Ordinal);

        watchdog.Evaluate(stage.Probe.Scope(stage.Probe.World, stage.Now + EvaluationSeconds));
        Assert.True(IsOpen());

        stage.Probe.World.Remove(outbound);
        Evaluate(stage, rule, EvaluationSeconds + 1);
        Assert.True(IsMove(stage.Probe.Sink.Issued[^1]), stage.Probe.Sink.Issued[^1].Canonical);
        watchdog.Evaluate(stage.Probe.Scope(stage.Probe.World, stage.Now + (2 * EvaluationSeconds) + 1));
        Assert.False(IsOpen());

        static bool IsUnanswered(AiAnomalyEvent e) => (e.Kind == AiAnomalyKind.UnansweredPilotRequest) && (e.SubjectKey == Arrival);

        bool IsOpen() =>
            stage.Engine.Scenario!.AiAnomalies.IsOpen(
                AiAnomalyKind.UnansweredPilotRequest,
                stage.Probe.Scope(stage.Probe.World, stage.Now).Position.PositionId,
                Arrival
            );
    }

    [Fact]
    public void TaxiOut_TheBlockersWaitOnTheAskerAndAskForNothing_IsIssuedTheAutoRoute()
    {
        if (_zoa is null)
        {
            return;
        }

        (Stage stage, _) = BlockedBothWays();
        stage.Probe.Waits.Set("test", Arrival, Departure);
        stage.Probe.Waits.Set("test", SecondBlocker, Departure);

        Evaluate(stage, new AnswerTaxiOutRule(), 0);
        Assert.Equal("TAXIAUTO 30", Assert.Single(stage.Probe.Sink.Issued).Canonical);
    }

    [Fact]
    public void TaxiOut_ABlockerWaitsOnTheAskerButAsksToTaxi_IsNotTaxied()
    {
        if (_zoa is null)
        {
            return;
        }

        (Stage stage, AircraftState arrival) = BlockedBothWays();
        TaxiInRequested(arrival, "S9", stage.Now);
        stage.Probe.Waits.Set("test", Arrival, Departure);
        stage.Probe.Waits.Set("test", SecondBlocker, Departure);

        Evaluate(stage, new AnswerTaxiOutRule(), 0);
        Assert.DoesNotContain(stage.Probe.Sink.Issued, IsMove);
    }

    [Fact]
    public void TaxiOut_OnlyOneOfTwoBlockersWaitsOnTheAsker_IsNotTaxied()
    {
        if (_zoa is null)
        {
            return;
        }

        (Stage stage, _) = BlockedBothWays();
        stage.Probe.Waits.Set("test", Arrival, Departure);

        Evaluate(stage, new AnswerTaxiOutRule(), 0);
        Assert.DoesNotContain(stage.Probe.Sink.Issued, IsMove);
    }

    private const string SecondBlocker = "SWA300";

    /// <summary>
    /// A departure asking for runway 30 at T/S1 with two aircraft standing in its way, one nose to nose with it on T (returned) and
    /// one on U (<see cref="SecondBlocker"/>), so no other route out is clear.
    /// </summary>
    private (Stage Stage, AircraftState Arrival) BlockedBothWays()
    {
        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now);
        AircraftState arrival = At(stage, Arrival, ("T", "S"), ("T", "S1"));
        stage.Probe.World.AddRange([departure, arrival, At(stage, SecondBlocker, ("U", "W"), ("U", "T"))]);
        return (stage, arrival);
    }

    /// <summary>At SFO, an arrival asking in over M1 head-on with an aircraft taxiing out on it.</summary>
    private (Stage Stage, AircraftState Outbound) SfoHeadOnOnM1()
    {
        AiPositionConfig ground = TestAiPositions.SfoGround(_zoa!);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground]);
        AiTestFixture.Tick(engine, 1);
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("SFO") ?? throw new InvalidOperationException("SFO layout missing");
        var stage = new Stage(engine, layout, new RuleProbe(engine, ground), engine.Scenario!.ElapsedSeconds);
        AircraftState arrival = At(stage, Arrival, ("M1", "B"), ("M1", "A"));
        AircraftState outbound = At(stage, Departure, ("M1", "M4"), ("M1", "A"));
        arrival.AirportId = "SFO";
        outbound.AirportId = "SFO";
        Taxi(stage, outbound, "TAXI M1 B");
        TaxiInRequested(arrival, SfoTerminal1Stand, stage.Now);
        stage.Probe.World.AddRange([arrival, outbound]);
        return (stage, outbound);
    }

    /// <summary>The reroute over V of an arrival kept off U, when a held push has reserved V: it is not taken.</summary>
    [Fact]
    public void TaxiIn_TheRerouteEntersAReservedAlley_StandsBy()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState arrival = At(stage, Arrival, ("W", "W5"), ("W", "B"));
        TaxiInRequested(arrival, "29", stage.Now);
        AircraftState departure = DepartureAtTS1(stage);
        Taxi(stage, departure, "TAXI T U W W1 30");
        AircraftState pusher = ParkedOn15(stage);
        stage.Probe.World.AddRange([arrival, departure, pusher]);
        var reservation = new GroundReservation
        {
            Holder = pusher,
            Stand = "15",
            StandNode = GroundNodeOf(stage.Layout.FindParkingByName("15"), "stand 15"),
            Layout = stage.Layout,
            Alley = stage.Layout.Nodes.Values.Where(node => node.Edges.All(edge => edge.MatchesTaxiway("V"))).Select(node => node.Id).ToHashSet(),
            WaitsOn = new HashSet<string>(StringComparer.Ordinal),
        };

        var rule = new AnswerTaxiInRule();
        for (int second = 0; second < EvaluationSeconds; second++)
        {
            AiRuleScope scope = stage.Probe.Scope(stage.Probe.World, stage.Now + second);
            scope.Reservations.Reserve(reservation);
            rule.Evaluate(scope);
            DispatchStandby(stage.Engine, stage.Probe);
        }

        string answer = Assert.Single(stage.Probe.Sink.Issued).Canonical;
        Assert.True(IsStandby(answer), answer);
    }

    /// <summary>A held request is judged every <see cref="TaxiChooser.HeldRecheckSeconds"/>, and at once when it changes.</summary>
    [Fact]
    public void TaxiOut_Held_IsJudgedAgainAfterTheRecheckTime_AndAtOnceWhenTheRequestChanges()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now);
        AircraftState arrival = At(stage, Arrival, ("W", "B"), ("U", "W"));
        Taxi(stage, arrival, "TAXI W U TE @29");
        stage.Probe.World.AddRange([departure, arrival]);
        var rule = new AnswerTaxiOutRule();

        var judgedAt = new SortedSet<double>();
        double now = stage.Now;
        while ((judgedAt.Count < 4) && (now < stage.Now + EvaluationSeconds))
        {
            now++;
            EvaluateAt(now);
        }

        List<double> times = [.. judgedAt];
        Assert.Equal(4, times.Count);
        Assert.Equal(2, times.Count(time => (time >= times[1]) && (time < times[1] + 10.0)));

        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now + 1);
        EvaluateAt(now + 1);
        Assert.Equal(now + 1, stage.Probe.Memos[Departure].HeldTaxi?.JudgedAtSeconds);

        void EvaluateAt(double at)
        {
            rule.Evaluate(stage.Probe.Scope(stage.Probe.World, at));
            DispatchStandby(stage.Engine, stage.Probe);
            if (stage.Probe.Memos[Departure].HeldTaxi is { } held)
            {
                judgedAt.Add(held.JudgedAtSeconds);
            }
        }
    }

    /// <summary>Simulated seconds after which a run whose aircraft have not all arrived is hung.</summary>
    private const int HangGuardSeconds = 900;

    /// <summary>A stand of SFO's Terminal 1 ramp that is entered over M1.</summary>
    private const string SfoTerminal1Stand = "B27";

    /// <summary>
    /// The Ground brain's full pass over the two aircraft until the departure holds short of runway 30 and the arrival is on its stand.
    /// </summary>
    private static GroundBrainRun RunUntilBothArrive(Stage stage, AircraftState departure, AircraftState arrival)
    {
        var run = new GroundBrainRun(stage.Engine, TestAiPositions.OakGround(stage.Engine.Scenario!.ArtccConfig!), [departure, arrival], 1);
        double start = stage.Engine.Scenario!.ElapsedSeconds;
        for (int second = 1; (second <= HangGuardSeconds) && !BothArrived(); second++)
        {
            run.Tick(start + second);
        }

        Assert.True(BothArrived(), $"hung: {Describe(departure)}; {Describe(arrival)}; {run.Issued}");
        return run;

        bool BothArrived() =>
            (departure.Phases?.CurrentPhase is HoldingShortPhase { ProtectsARunway: true }) && (arrival.Phases?.CurrentPhase is AtParkingPhase);

        static string Describe(AircraftState aircraft) =>
            $"{aircraft.Callsign} {aircraft.Phases?.CurrentPhase?.Name} at {aircraft.GroundSpeed:F0} kt, "
            + $"yielding to {aircraft.Ground.AutoYieldTarget}";
    }

    /// <summary>OAK Ground over a real engine, with the time the test starts at.</summary>
    private sealed record Stage(SimulationEngine Engine, AirportGroundLayout Layout, RuleProbe Probe, double Now);

    private Stage NewStage()
    {
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        // The first second fills the roster of positions that answer pilots; without it a standby never reaches the request.
        AiTestFixture.Tick(engine, 1);
        AirportGroundLayout layout = engine.ResolveGroundLayout(engine.FindAircraft(AiTestFixture.Callsign)!)!;
        return new Stage(engine, layout, new RuleProbe(engine, ground), engine.Scenario!.ElapsedSeconds);
    }

    private static AircraftState At(Stage stage, string callsign, (string A, string B) at, (string A, string B) toward) =>
        HoldingOnTheTaxiway(stage.Engine, stage.Layout, callsign, Crossing(stage, at), Crossing(stage, toward));

    private static LatLon Crossing(Stage stage, (string A, string B) taxiways) =>
        GroundNodeOf(stage.Layout.FindIntersectionNode(taxiways.A, taxiways.B), $"{taxiways.A}/{taxiways.B} intersection").Position;

    private static AircraftState DepartureAtTS1(Stage stage) => At(stage, Departure, ("T", "S1"), ("U", "T"));

    private static AircraftState ParkedOn15(Stage stage)
    {
        GroundNode stand = GroundNodeOf(stage.Layout.FindParkingByName("15"), "stand 15");
        LatLon ahead = GeoMath.ProjectPoint(stand.Position, stand.TrueHeading!.Value, 0.05);
        AircraftState parked = HoldingOnTheTaxiway(stage.Engine, stage.Layout, "SWA300", stand.Position, ahead);
        parked.Phases = new PhaseList();
        parked.Phases.Add(new AtParkingPhase());
        parked.Phases.Start(CommandDispatcher.BuildMinimalContext(parked, ActiveRunways.Empty, stage.Layout));
        parked.Ground.ParkingSpot = "15";
        return parked;
    }

    private static void Taxi(Stage stage, AircraftState aircraft, string command)
    {
        CommandResult result = stage.Engine.SendCommand(aircraft.Callsign, command);
        Assert.True(result.Success, $"{aircraft.Callsign} {command}: {result.Message}");
    }

    /// <summary>
    /// The rule over the probe's world, once a second from <paramref name="fromSeconds"/> on, each standby dispatched as it is said.
    /// </summary>
    private static void Evaluate(Stage stage, IDecisionRule rule, int fromSeconds)
    {
        for (int second = 0; second < EvaluationSeconds; second++)
        {
            rule.Evaluate(stage.Probe.Scope(stage.Probe.World, stage.Now + fromSeconds + second));
            DispatchStandby(stage.Engine, stage.Probe);
        }
    }

    /// <summary>The test's premise: the auto-route the aircraft would get drives U.</summary>
    private static void AssertAutoDrivesU(Stage stage, AircraftState aircraft, TaxiDestination to)
    {
        AiRuleScope scope = stage.Probe.Scope(stage.Probe.World, stage.Now);
        TaxiRoute? route = TaxiInstruction.PreviewAuto(scope, aircraft, stage.Layout, to);
        Assert.NotNull(route);
        List<string> driven = TaxiRouteFormatter.CleanTaxiwaySequence(route);
        Assert.True(driven.Contains("U"), $"{to.Auto} for {aircraft.Callsign} drives {string.Join(' ', driven)}");
    }
}
