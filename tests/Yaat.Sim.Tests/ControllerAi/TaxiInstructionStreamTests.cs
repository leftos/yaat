using Xunit;
using Yaat.ControllerAi;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>What AI Ground sends for a taxi request, one scene for each kind of answer.</summary>
public class TaxiInstructionStreamTests
{
    private const string Departure = "SWA200";
    private const string Arrival = "SWA100";
    private const string Third = "SWA300";

    /// <summary>Seconds of evaluations: past every think time and transmission gap several times over.</summary>
    private const int EvaluationSeconds = 40;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public TaxiInstructionStreamTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void FirstChoice_IsTheTaxiNamingItsTaxiways()
    {
        if (_zoa is null)
        {
            return;
        }

        Scene scene = FirstChoice();

        AssertTaxi(scene, "TAXI T U W 30");
    }

    [Fact]
    public void Reroute_IsTheTaxiClearOfTheTraffic()
    {
        if (_zoa is null)
        {
            return;
        }

        Scene scene = Rerouted();

        AssertTaxi(scene, "TAXI W V T TE @29");
        Assert.Contains($"rerouted clear of {Departure}", scene.Probe.Sink.Issued[0].Intent.Rationale, StringComparison.Ordinal);
    }

    [Fact]
    public void NothingToDrive_IsTheBareRunway()
    {
        if (_zoa is null)
        {
            return;
        }

        Scene scene = AtTheBar();

        AssertTaxi(scene, "TAXI 30");
        Assert.Null(scene.Probe.Memos[Departure].IssuedTaxi);
    }

    [Theory]
    [InlineData(true, "STBY traffic SWA taxiing southeast on W")]
    [InlineData(false, "STBY traffic SWA on T")]
    public void OneBlocker_IsAStandbyNamingIt(bool hasRoute, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Scene scene = hasRoute ? BehindOneTaxiing() : BehindOneStanding();
        AircraftState blocker = scene.World.Single(aircraft => aircraft.Callsign == Arrival);

        AssertStandby(scene, expected, GroundTrafficSaid.Traffic(blocker, scene.Layout, hasRoute).Words);
    }

    [Fact]
    public void SeveralBlockers_AreAStandbyForMultipleAircraft()
    {
        if (_zoa is null)
        {
            return;
        }

        Scene scene = BehindSeveral();

        AssertStandby(scene, $"STBY {TaxiChooser.MultipleAircraft.Coded}", TaxiChooser.MultipleAircraft.Words);
    }

    [Fact]
    public void NoRouteInWords_IsAStandbyForTheRoute()
    {
        if (_zoa is null)
        {
            return;
        }

        Scene scene = NoRoute();

        AssertStandby(scene, $"STBY {TaxiChooser.WorkingOnRoute.Coded}", TaxiChooser.WorkingOnRoute.Words);
    }

    /// <summary>A standby judged on a tick that cannot send it, said on the next when the traffic has moved.</summary>
    [Fact]
    public void CachedStandby_SaidLater_KeepsTheWordsItWasJudgedWith()
    {
        if (_zoa is null)
        {
            return;
        }

        Scene scene = OakScene();
        AircraftState departure = DepartureAtTS1(scene);
        AskedAt(departure, PilotPendingRequestKind.Taxi, scene.Now - 100);
        AircraftState arrival = At(scene, Arrival, ("W", "B"), ("U", "W"));
        Taxi(scene, arrival, "TAXI W U TE @29");
        scene.World.AddRange([departure, arrival]);
        var rule = new AnswerTaxiOutRule();
        PilotSpeechText judged = GroundTrafficSaid.Traffic(arrival, scene.Layout, true).Words;
        Assert.Empty(scene.Run(rule, 0, 1).Probe.Sink.Issued);

        arrival.Position = Crossing(scene, ("T", "S"));
        scene.Run(rule, 1, 1);

        AssertStandby(scene, "STBY traffic SWA taxiing southeast on W", judged);
    }

    [Theory]
    [InlineData("OAK", "T", "S1", null, "30")]
    [InlineData("OAK", "W", "W5", "29", null)]
    [InlineData("SFO", "M2", "A", null, "28L")]
    [InlineData("SFO", "A", "T5B", "A2", null)]
    public void Taxi_InTheCoresTerms_IsWordedAsTheWordingItself(string airport, string first, string second, string? stand, string? runway)
    {
        if (_zoa is null)
        {
            return;
        }

        Scene scene = (airport == "OAK") ? OakScene() : SfoScene();
        AircraftState asker = At(scene, Departure, (first, second), (first, second));
        asker.AirportId = airport;
        AiRuleScope scope = scene.Probe.Scope([asker], scene.Now);
        var routes = new RouteService(scope);
        var goal = new TaxiGoal(runway, stand);
        RouteInMind found = routes.Find(new RouteQuery(asker.Callsign, goal, new HashSet<(int From, int To)>(), null))!;
        WordedRoute worded = routes.Word(found)!;
        var to = new TaxiDestination(runway, stand);
        ExplicitTaxi wording = TaxiInstruction.For(scope, asker, scene.Layout, new PlannedTaxi(routes.RouteOf(found.Ticket), to))!;

        Assert.Equal(wording.Canonical, InstructionWords.For(new Instruction.Taxi(worded.Taxiways, goal, worded.Ticket, worded.HoldShortOf, null)));
    }

    private Scene FirstChoice()
    {
        Scene scene = OakScene();
        AircraftState departure = DepartureAtTS1(scene);
        AskedAt(departure, PilotPendingRequestKind.Taxi, scene.Now);
        scene.World.Add(departure);
        return scene.Run(new AnswerTaxiOutRule(), 0, EvaluationSeconds);
    }

    /// <summary>The arrival's first choice is U, which the departure comes down: 28R in use sets no flow on it.</summary>
    private Scene Rerouted()
    {
        Scene scene = NewScene(TestAiPositions.OakGround(_zoa!), "OAK", "28R");
        AircraftState arrival = At(scene, Arrival, ("W", "W5"), ("W", "B"));
        TaxiInRequested(arrival, "29", scene.Now);
        AircraftState departure = DepartureAtTS1(scene);
        Taxi(scene, departure, "TAXI T U W W1 30");
        scene.World.AddRange([arrival, departure]);
        return scene.Run(new AnswerTaxiInRule(), 0, EvaluationSeconds);
    }

    private Scene BehindOneTaxiing()
    {
        Scene scene = OakScene();
        AircraftState departure = DepartureAtTS1(scene);
        AskedAt(departure, PilotPendingRequestKind.Taxi, scene.Now);
        AircraftState arrival = At(scene, Arrival, ("W", "B"), ("U", "W"));
        Taxi(scene, arrival, "TAXI W U TE @29");
        scene.World.AddRange([departure, arrival]);
        return scene.Run(new AnswerTaxiOutRule(), 0, EvaluationSeconds);
    }

    private Scene BehindOneStanding()
    {
        Scene scene = OakScene();
        AircraftState departure = DepartureAtTS1(scene);
        AskedAt(departure, PilotPendingRequestKind.Taxi, scene.Now);
        scene.World.AddRange([departure, At(scene, Arrival, ("T", "S"), ("T", "S1"))]);
        return scene.Run(new AnswerTaxiOutRule(), 0, EvaluationSeconds);
    }

    private Scene BehindSeveral()
    {
        Scene scene = OakScene();
        AircraftState departure = DepartureAtTS1(scene);
        AskedAt(departure, PilotPendingRequestKind.Taxi, scene.Now);
        scene.World.AddRange([departure, At(scene, Arrival, ("T", "S"), ("T", "S1")), At(scene, Third, ("U", "W"), ("U", "T"))]);
        return scene.Run(new AnswerTaxiOutRule(), 0, EvaluationSeconds);
    }

    private Scene NoRoute()
    {
        Scene scene = OakScene();
        AircraftState arrival = ParkedOn(scene, Arrival, "GA13");
        TaxiInRequested(arrival, "GA14", scene.Now);
        scene.World.Add(arrival);
        return scene.Run(new AnswerTaxiInRule(), 0, EvaluationSeconds);
    }

    private Scene AtTheBar()
    {
        Scene scene = OakScene();
        AircraftState departure = DepartureAtTS1(scene);
        AiRuleScope scope = scene.Probe.Scope(scene.World, scene.Now);
        TaxiRoute route = TaxiInstruction.PreviewAuto(scope, departure, scene.Layout, TaxiDestination.ToRunway("30"))!;
        DirectionalEdge last = route.Segments[^1].Edge;
        departure.Position = last.ToNode.Position;
        departure.TrueHeading = new TrueHeading(GeoMath.BearingTo(last.FromNode.Position, last.ToNode.Position));
        AskedAt(departure, PilotPendingRequestKind.Taxi, scene.Now);
        scene.World.Add(departure);
        return scene.Run(new AnswerTaxiOutRule(), 0, EvaluationSeconds);
    }

    private Scene OakScene() => NewScene(TestAiPositions.OakGround(_zoa!), "OAK", null);

    private Scene SfoScene() => NewScene(TestAiPositions.SfoGround(_zoa!), "SFO", null);

    private Scene NewScene(AiPositionConfig ground, string airport, string? runwayInUse)
    {
        SimulationEngine engine = AiTestFixture.LoadWith(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground], runwayInUse, p => new ObserverBrain(p));
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        // The first second fills the roster of positions that answer pilots; without it a standby never reaches the request.
        AiTestFixture.Tick(engine, 1);
        AirportGroundLayout layout =
            new TestAirportGroundData().GetLayout(airport) ?? throw new InvalidOperationException($"{airport} layout missing");
        return new Scene(engine, ground, layout, new RuleProbe(engine, ground), engine.Scenario!.ElapsedSeconds);
    }

    private static void AssertTaxi(Scene scene, string canonical)
    {
        AiCommandRequest said = Assert.Single(scene.Probe.Sink.Issued);
        Assert.Equal((canonical, (PilotSpeechText?)null), (said.Canonical, said.StandbyWords));
    }

    private static void AssertStandby(Scene scene, string canonical, PilotSpeechText words)
    {
        AiCommandRequest said = Assert.Single(scene.Probe.Sink.Issued);
        Assert.Equal((canonical, (PilotSpeechText?)words), (said.Canonical, said.StandbyWords));
    }

    private static AircraftState At(Scene scene, string callsign, (string A, string B) at, (string A, string B) toward) =>
        HoldingOnTheTaxiway(scene.Engine, scene.Layout, callsign, Crossing(scene, at), Crossing(scene, toward));

    private static LatLon Crossing(Scene scene, (string A, string B) taxiways) =>
        GroundNodeOf(scene.Layout.FindIntersectionNode(taxiways.A, taxiways.B), $"{taxiways.A}/{taxiways.B} intersection").Position;

    private static AircraftState DepartureAtTS1(Scene scene) => At(scene, Departure, ("T", "S1"), ("U", "T"));

    private static AircraftState ParkedOn(Scene scene, string callsign, string standName)
    {
        GroundNode stand = GroundNodeOf(scene.Layout.FindParkingByName(standName), $"stand {standName}");
        LatLon ahead = GeoMath.ProjectPoint(stand.Position, stand.TrueHeading!.Value, 0.05);
        AircraftState parked = HoldingOnTheTaxiway(scene.Engine, scene.Layout, callsign, stand.Position, ahead);
        parked.Phases = new PhaseList();
        parked.Phases.Add(new AtParkingPhase());
        parked.Phases.Start(CommandDispatcher.BuildMinimalContext(parked, ActiveRunways.Empty, scene.Layout));
        parked.Ground.ParkingSpot = standName;
        return parked;
    }

    private static void Taxi(Scene scene, AircraftState aircraft, string command)
    {
        CommandResult result = scene.Engine.SendCommand(aircraft.Callsign, command);
        Assert.True(result.Success, $"{aircraft.Callsign} {command}: {result.Message}");
    }

    /// <summary>One ground position over a real engine.</summary>
    private sealed record Scene(SimulationEngine Engine, AiPositionConfig Ground, AirportGroundLayout Layout, RuleProbe Probe, double Now)
    {
        public List<AircraftState> World => Probe.World;

        /// <summary>The rule over the world once a second, each standby dispatched as it is said.</summary>
        public Scene Run(IDecisionRule rule, int fromSeconds, int seconds)
        {
            for (int second = fromSeconds; second < fromSeconds + seconds; second++)
            {
                rule.Evaluate(Probe.Scope(World, Now + second));
                DispatchStandby(Engine, Probe);
            }

            return this;
        }
    }
}
