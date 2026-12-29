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

    /// <summary>How long a standby stands before it is judged again, seconds: the core's constant, which this project cannot name.</summary>
    private const double HeldRecheckSeconds = 5.0;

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
        Assert.Equal("TAXI T U W 30", stage.Probe.Sink.Issued[1].Canonical);
    }

    [Theory]
    [InlineData("OAK", false, "TAXI T U W 30")]
    [InlineData("OAK", true, "TAXI W U TE @29")]
    [InlineData("SFO", false, "TAXI A L LF F 28L")]
    [InlineData("SFO", true, "TAXI A T5B @C9")]
    public void Taxi_OnAClearField_NamesEveryTaxiwayOfTheRoutersRoute(string airport, bool taxiIn, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = (airport == "OAK") ? NewStage() : NewSfoStage();
        AircraftState asker = (airport, taxiIn) switch
        {
            ("OAK", false) => DepartureAtTS1(stage),
            ("OAK", true) => At(stage, Arrival, ("W", "W5"), ("W", "B")),
            (_, false) => AtSfo(stage, Departure, ("M2", "A"), ("M2", "B")),
            _ => AtSfo(stage, Arrival, ("A", "M1"), ("A", "T5B")),
        };
        string token = expected[(expected.LastIndexOf(' ') + 1)..];
        TaxiDestination to = taxiIn ? TaxiDestination.ToParking(token[1..]) : TaxiDestination.ToRunway(token);
        TaxiRoute routers = RoutersRoute(stage, asker, to);

        Assert.Equal(expected, FirstAnswer(stage, asker, taxiIn ? token[1..] : null));
        Assert.Equal(NodesOf(routers), NodesOf(RouteOf(stage, asker, expected)));
    }

    [Fact]
    public void TaxiIn_TheRouteNamesOneTaxiway_IsWordedWithIt()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState asker = ParkedOn(stage, Arrival, "SIG4");

        Assert.Equal("TAXI D @GA7", FirstAnswer(stage, asker, "GA7"));
    }

    [Fact]
    public void TaxiIn_TheRouteNamesNoTaxiway_IsWordedAsTheBareDestination()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState asker = ParkedOn(stage, Arrival, "32");
        Assert.Empty(TaxiRouteFormatter.CleanTaxiwaySequence(RoutersRoute(stage, asker, TaxiDestination.ToParking("31"))));

        Assert.Equal("TAXI @31", FirstAnswer(stage, asker, "31"));
    }

    [Fact]
    public void TaxiIn_TheWordsResolveToAnotherRoute_ThatRouteIsTheOneRemembered()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewSfoStage();
        AircraftState asker = InboundOnAAtSfo(stage);

        Assert.Equal(WordedOverM2, FirstAnswer(stage, asker, SfoStandOverM5));
        IssuedTaxi issued = Assert.IsType<IssuedTaxi>(stage.Probe.Memos[Arrival].IssuedTaxi);
        Assert.Equal(NodesOf(RouteOf(stage, asker, WordedOverM2)), NodesOf(issued.Route));
        Assert.NotEqual(NodesOf(RoutersRoute(stage, asker, TaxiDestination.ToParking(SfoStandOverM5))), NodesOf(issued.Route));
    }

    /// <summary>
    /// The words of the taxi in to A2 resolve to a route that also drives M2, which the router's own does not. An aircraft coming in on
    /// M2 is head-on with the worded route alone: the taxi is not issued.
    /// </summary>
    [Fact]
    public void TaxiIn_OnlyTheWordedRouteMeetsTrafficHeadOn_IsNotIssued()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewSfoStage();
        AircraftState asker = InboundOnAAtSfo(stage);
        AircraftState inbound = AtSfo(stage, Departure, ("M2", "B"), ("M2", "A"));
        Taxi(stage, inbound, "TAXI M2 @2-2");
        stage.Probe.World.Add(inbound);
        Assert.DoesNotContain(
            TaxiConflictKind.HeadOn,
            ConflictKinds(stage, asker, RoutersRoute(stage, asker, TaxiDestination.ToParking(SfoStandOverM5)))
        );
        Assert.Contains(TaxiConflictKind.HeadOn, ConflictKinds(stage, asker, RouteOf(stage, asker, WordedOverM2)));

        string answer = FirstAnswer(stage, asker, SfoStandOverM5);
        Assert.True(IsStandby(answer) && (answer != NoRouteSaid), answer);
    }

    /// <summary>
    /// A request whose route cannot be put into words (GA13 to GA14 over F: the router has a route, its words resolve to none) and one
    /// the router finds no route for (8 to 8B): one standby, an open anomaly, a new judgement every recheck time and never a taxi; once
    /// it can be answered it is, and the anomaly closes.
    /// </summary>
    [Theory]
    [InlineData("GA13", "GA14", true)]
    [InlineData("8", "8B", false)]
    public void TaxiIn_NoRouteInWords_StandsByOnceWithAnAnomaly_ThenTaxiesOnceItCanBeAnswered(string stand, string asked, bool routerFindsOne)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState asker = ParkedOn(stage, Arrival, stand);
        TaxiRoute? routers = TaxiInstruction.PreviewAuto(
            stage.Probe.Scope(stage.Probe.World, stage.Now),
            asker,
            stage.Layout,
            TaxiDestination.ToParking(asked)
        );
        Assert.Equal(routerFindsOne, routers is not null);

        var judgedAt = new SortedSet<double>();
        var rule = new AnswerTaxiInRule();
        TaxiInRequested(asker, asked, stage.Now);
        stage.Probe.World.Add(asker);
        for (int second = 0; second < EvaluationSeconds; second++)
        {
            rule.Evaluate(stage.Probe.Scope(stage.Probe.World, stage.Now + second));
            DispatchStandby(stage.Engine, stage.Probe);
            if (stage.Probe.Memos[Arrival].HeldTaxi is { } held)
            {
                judgedAt.Add(held.JudgedAtSeconds);
            }
        }

        Assert.Equal(NoRouteSaid, Assert.Single(stage.Probe.Sink.Issued).Canonical);
        Assert.True(judgedAt.Count >= 3, string.Join(' ', judgedAt));
        Assert.All(judgedAt.Zip(judgedAt.Skip(1)), pair => Assert.True(pair.Second - pair.First >= HeldRecheckSeconds));
        Assert.Equal([Arrival], stage.Probe.Waits.Reach(new HashSet<string>(StringComparer.Ordinal) { Arrival }, [asker]));
        AiAnomalyEvent opened = Assert.Single(stage.Engine.Scenario!.AiAnomalies.Drain(), e => e.SubjectKey == Arrival);
        Assert.Equal((AiAnomalyKind.UnansweredPilotRequest, AiAnomalyEventKind.Opened), (opened.Kind, opened.Event));
        Assert.Equal($"Taxi request has no taxi route in words to @{asked}", opened.Detail);

        var watchdog = new UnansweredPilotRequestRule();
        watchdog.Evaluate(stage.Probe.Scope(stage.Probe.World, stage.Now + EvaluationSeconds));
        Assert.Empty(stage.Engine.Scenario!.AiAnomalies.Drain());

        asker.PendingPilotRequest!.ParkingName = "29";
        Evaluate(stage, rule, EvaluationSeconds + 1);
        AiCommandRequest taxi = stage.Probe.Sink.Issued[^1];
        Assert.True(IsTaxiTo(taxi.Canonical, "@29"), taxi.Canonical);
        watchdog.Evaluate(stage.Probe.Scope(stage.Probe.World, stage.Now + (2 * EvaluationSeconds) + 1));
        Assert.Equal(AiAnomalyEventKind.Closed, Assert.Single(stage.Engine.Scenario!.AiAnomalies.Drain()).Event);
    }

    /// <summary>
    /// From runway 1L just past M, facing H, the words of the taxi in to 2-2B resolve to a route that stops on H, short of the stand
    /// the router's route reaches: they do not count, and the answer is the standby.
    /// </summary>
    [Fact]
    public void TaxiIn_TheWordsEndShortOfTheStand_AreNeverIssued()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewSfoStage();
        AircraftState asker = AtSfo(stage, Arrival, ("M", "RWY01L/19R"), ("H", "RWY01L/19R"));
        asker.Position = GeoMath.ProjectPoint(asker.Position, asker.TrueHeading, 120.0 / GeoMath.FeetPerNm);
        int stand = GroundNodeOf(stage.Layout.FindParkingByName("2-2B"), "stand 2-2B").Id;
        TaxiRoute routers = RoutersRoute(stage, asker, TaxiDestination.ToParking("2-2B"));
        Assert.Equal(stand, routers.Segments[^1].ToNodeId);
        string words = $"TAXI {string.Join(' ', TaxiRouteFormatter.CleanTaxiwaySequence(routers))} @2-2B";
        Assert.Equal("TAXI M1 M2 @2-2B", words);
        Assert.NotEqual(stand, RouteOf(stage, asker, words).Segments[^1].ToNodeId);

        TaxiInRequested(asker, "2-2B", stage.Now - 100);
        var ask = new TaxiAsk(asker, new AiAircraftMemo(), asker.PendingPilotRequest!, "answer-taxi-in");
        AiRuleScope scope = stage.Probe.Scope([asker], stage.Now);
        Assert.Equal(TaxiAnswerOutcome.Held, TaxiChooser.Answer(scope, ask, TaxiDestination.ToParking("2-2B"), "test"));
        TaxiDecision.Hold hold = Assert.IsType<HeldTaxi>(ask.Memo.HeldTaxi).Decision;
        Assert.Equal(NoRouteSaid, $"STBY {hold.Said.Coded}");
    }

    /// <summary>
    /// A departure standing at the bar of the runway it asks for has nothing to drive: it is told the taxi, which succeeds and answers its
    /// request, and no route is remembered for it.
    /// </summary>
    [Fact]
    public void TaxiOut_AtTheBarOfItsRunway_IsAnsweredWithTheBareRunway()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState asker = ShortOfTheBarOf30(stage, 0.0);

        Assert.Equal("TAXI 30", FirstAnswer(stage, asker, null));
        Assert.Null(stage.Probe.Memos[Departure].IssuedTaxi);
        CommandResult result = stage.Engine.SendCommand(Departure, "TAXI 30");
        Assert.True(result.Success, result.Message);
        Assert.Contains("Already at runway 30", result.Message, StringComparison.Ordinal);
        Assert.False(asker.PendingPilotRequest!.IsOpen);
    }

    [Fact]
    public void TaxiOut_NearTheBarOfItsRunway_IsGivenARoute()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState asker = ShortOfTheBarOf30(stage, 250.0);

        string answer = FirstAnswer(stage, asker, null);
        Assert.True(IsTaxiTo(answer, "30"), answer);
        Assert.NotEmpty(Assert.IsType<IssuedTaxi>(stage.Probe.Memos[Departure].IssuedTaxi).Route.Segments);
    }

    [Fact]
    public void TaxiIn_OnTheStandItAsksFor_IsAnsweredWithTheBareStand()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState asker = ParkedOn(stage, Arrival, "29");

        Assert.Equal("TAXI @29", FirstAnswer(stage, asker, "29"));
        CommandResult result = stage.Engine.SendCommand(Arrival, "TAXI @29");
        Assert.True(result.Success, result.Message);
        Assert.False(asker.PendingPilotRequest!.IsOpen);
    }

    /// <summary>A departure holding on its way to runway 30, <paramref name="shortFt"/> before the bar its route ends at.</summary>
    private static AircraftState ShortOfTheBarOf30(Stage stage, double shortFt)
    {
        AircraftState asker = DepartureAtTS1(stage);
        TaxiRoute route = RoutersRoute(stage, asker, TaxiDestination.ToRunway("30"));
        DirectionalEdge last = route.Segments[^1].Edge;
        double backDeg = GeoMath.BearingTo(last.ToNode.Position, last.FromNode.Position);
        asker.Position = GeoMath.ProjectPoint(last.ToNode.Position, new TrueHeading(backDeg), shortFt / GeoMath.FeetPerNm);
        asker.TrueHeading = new TrueHeading(backDeg + 180.0);
        return asker;
    }

    /// <summary>
    /// The taxi in to A2 at SFO while a held push reserves M1, which the router's route drives, or M2, which only its words do: held for
    /// the push either way, by one standby and a wait on the pusher, and taxied on the first pass after the push is gone.
    /// </summary>
    [Theory]
    [InlineData("M1")]
    [InlineData("M2")]
    public void TaxiIn_TheTaxiEntersAReservedAlley_StandsByOnce_ThenTaxiesAtOnceWhenThePushIsGone(string alley)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewSfoStage();
        AircraftState asker = InboundOnAAtSfo(stage);
        TaxiInRequested(asker, SfoStandOverM5, stage.Now);
        GroundReservation reservation = ReservedAtSfo(stage, asker, alley, []);
        TaxiRoute rough = Assert.IsType<TaxiRoute>(ReservedTaxiHold.RouteToParking(asker, reservation.Layout, SfoStandOverM5));
        Assert.Equal(alley == "M1", reservation.RouteEntersAlley(rough));
        Assert.Equal(alley == "M1", reservation.RouteEntersAlley(RoutersRoute(stage, asker, TaxiDestination.ToParking(SfoStandOverM5))));
        Assert.True(reservation.RouteEntersAlley(RouteOf(stage, asker, WordedOverM2)));

        var rule = new AnswerTaxiInRule();
        const int gone = 23;
        for (int second = 0; second < gone; second++)
        {
            EvaluateReserved(stage, rule, second, reservation);
        }

        string all = string.Join(" | ", stage.Probe.Sink.Issued.Select(issued => issued.Canonical));
        Assert.True(stage.Probe.Sink.Issued.Count == 1, all);
        Assert.Equal("STBY company B738 pushing off parking 2-2 ahead of you", all);
        Assert.Contains(SecondBlocker, stage.Probe.Waits.Reach(new HashSet<string>(StringComparer.Ordinal) { Arrival }, [asker]));

        EvaluateReserved(stage, rule, gone, null);
        Assert.Equal(WordedOverM2, stage.Probe.Sink.Issued[^1].Canonical);
        Assert.DoesNotContain(SecondBlocker, stage.Probe.Waits.Reach(new HashSet<string>(StringComparer.Ordinal) { Arrival }, [asker]));
    }

    /// <summary>
    /// A held push that reserves an alley neither the router's route nor its words enter, and one that reserves M2 while waiting on the
    /// asker itself, which would close a circle of waits: neither holds the taxi.
    /// </summary>
    [Theory]
    [InlineData("T9", false)]
    [InlineData("M2", true)]
    public void TaxiIn_AReservationThatDoesNotHoldTheAsker_IsTaxied(string alley, bool waitsOnTheAsker)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewSfoStage();
        AircraftState asker = InboundOnAAtSfo(stage);
        TaxiInRequested(asker, SfoStandOverM5, stage.Now);
        GroundReservation reservation = ReservedAtSfo(stage, asker, alley, waitsOnTheAsker ? [Arrival] : []);

        var rule = new AnswerTaxiInRule();
        for (int second = 0; second < EvaluationSeconds; second++)
        {
            EvaluateReserved(stage, rule, second, reservation);
        }

        Assert.Equal(WordedOverM2, Assert.Single(stage.Probe.Sink.Issued).Canonical);
    }

    /// <summary>
    /// The reservation of <paramref name="alley"/> by a B738 parked on SFO's 2-2 whose push waits on <paramref name="waitsOn"/>; it and
    /// <paramref name="asker"/> join the world.
    /// </summary>
    private static GroundReservation ReservedAtSfo(Stage stage, AircraftState asker, string alley, HashSet<string> waitsOn)
    {
        AircraftState pusher = ParkedOn(stage, SecondBlocker, "2-2");
        pusher.AirportId = "SFO";
        stage.Probe.World.AddRange([asker, pusher]);
        AirportGroundLayout layout = stage.Probe.Scope(stage.Probe.World, stage.Now).Tick.LayoutFor(asker)!;
        HashSet<int> nodes = [.. layout.Nodes.Values.Where(node => node.Edges.All(edge => edge.MatchesTaxiway(alley))).Select(node => node.Id)];
        Assert.NotEmpty(nodes);
        return new GroundReservation
        {
            Holder = pusher,
            Stand = "2-2",
            StandNode = GroundNodeOf(layout.FindParkingByName("2-2"), "stand 2-2"),
            Layout = layout,
            Alley = nodes,
            WaitsOn = waitsOn,
        };
    }

    /// <summary>One pass of the rule, <paramref name="second"/> after the start, with the reservation made on it, if any.</summary>
    private static void EvaluateReserved(Stage stage, AnswerTaxiInRule rule, int second, GroundReservation? reservation)
    {
        AiRuleScope scope = stage.Probe.Scope(stage.Probe.World, stage.Now + second);
        if (reservation is not null)
        {
            scope.Reservations.Reserve(reservation);
        }

        rule.Evaluate(scope);
        DispatchStandby(stage.Engine, stage.Probe);
    }

    private const string NoRouteSaid = "STBY working on your route";

    /// <summary>A stand of SFO's Terminal 1 ramp whose way in is M1 and M5.</summary>
    private const string SfoStandOverM5 = "A2";

    private const string WordedOverM2 = "TAXI A M1 M5 @A2";

    /// <summary>An arrival at SFO on A at T5B, facing M1.</summary>
    private static AircraftState InboundOnAAtSfo(Stage stage) => AtSfo(stage, Arrival, ("A", "T5B"), ("A", "M1"));

    /// <summary>
    /// The one answer <paramref name="asker"/> gets to a taxi request, to <paramref name="parking"/> or, when null, to the runway in use.
    /// </summary>
    private static string FirstAnswer(Stage stage, AircraftState asker, string? parking)
    {
        if (parking is null)
        {
            AskedAt(asker, PilotPendingRequestKind.Taxi, stage.Now);
        }
        else
        {
            TaxiInRequested(asker, parking, stage.Now);
        }

        stage.Probe.World.Add(asker);
        Evaluate(stage, (parking is null) ? new AnswerTaxiOutRule() : new AnswerTaxiInRule(), 0);
        return Assert.Single(stage.Probe.Sink.Issued).Canonical;
    }

    private static TaxiRoute RoutersRoute(Stage stage, AircraftState aircraft, TaxiDestination to) =>
        Assert.IsType<TaxiRoute>(TaxiInstruction.PreviewAuto(stage.Probe.Scope(stage.Probe.World, stage.Now), aircraft, stage.Layout, to));

    /// <summary>The route the text of a taxi resolves to for the aircraft where it stands.</summary>
    private static TaxiRoute RouteOf(Stage stage, AircraftState aircraft, string canonical)
    {
        TaxiCommand taxi = Assert.IsType<TaxiCommand>(Assert.Single(Assert.Single(CommandParser.ParseCompound(canonical).Value!.Blocks).Commands));
        AiRuleScope scope = stage.Probe.Scope(stage.Probe.World, stage.Now);
        return Assert.IsType<TaxiRoute>(GroundCommandHandler.ResolveTaxiRoute(aircraft, taxi, stage.Layout, TaxiInstruction.DispatchOf(scope)));
    }

    private static List<(int From, int To)> NodesOf(TaxiRoute route) => [.. route.Segments.Select(segment => (segment.FromNodeId, segment.ToNodeId))];

    private static List<TaxiConflictKind> ConflictKinds(Stage stage, AircraftState asker, TaxiRoute route)
    {
        AiRuleScope scope = stage.Probe.Scope(stage.Probe.World, stage.Now);
        AirportGroundLayout layout = scope.Tick.LayoutFor(asker)!;
        return
        [
            .. TaxiRouteConflicts
                .Find(layout, asker, route, TaxiRouteConflicts.TrafficFor(scope, asker, layout), 0)
                .Select(conflict => conflict.Kind),
        ];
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
        Assert.Equal("TAXI W U TE @29", Assert.Single(stage.Probe.Sink.Issued).Canonical);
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
        Assert.Equal("TAXI T U W 30", Assert.Single(stage.Probe.Sink.Issued).Canonical);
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
        Assert.Equal("TAXI T U W 30", Assert.Single(stage.Probe.Sink.Issued).Canonical);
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
    public void TaxiOut_TheBlockersWaitOnTheAskerAndAskForNothing_IsIssuedTheFirstChoice()
    {
        if (_zoa is null)
        {
            return;
        }

        (Stage stage, _) = BlockedBothWays();
        stage.Probe.Waits.Set("test", Arrival, Departure);
        stage.Probe.Waits.Set("test", SecondBlocker, Departure);

        Evaluate(stage, new AnswerTaxiOutRule(), 0);
        Assert.Equal("TAXI T U W 30", Assert.Single(stage.Probe.Sink.Issued).Canonical);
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
        Stage stage = NewSfoStage();
        AircraftState arrival = AtSfo(stage, Arrival, ("M1", "B"), ("M1", "A"));
        AircraftState outbound = AtSfo(stage, Departure, ("M1", "M4"), ("M1", "A"));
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

    /// <summary>A held request is judged every <see cref="HeldRecheckSeconds"/>, and at once when it changes.</summary>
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

    /// <summary>
    /// A standby judged on a tick that cannot send it yet is said on the next with the words it was judged with, though the traffic has
    /// moved to another taxiway since.
    /// </summary>
    [Fact]
    public void TaxiOut_TheTrafficHasMovedSinceTheStandbyWasJudged_SaysTheWordsItWasJudgedWith()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now - 100);
        AircraftState arrival = At(stage, Arrival, ("W", "B"), ("U", "W"));
        Taxi(stage, arrival, "TAXI W U TE @29");
        stage.Probe.World.AddRange([departure, arrival]);
        var rule = new AnswerTaxiOutRule();

        rule.Evaluate(stage.Probe.Scope(stage.Probe.World, stage.Now));
        Assert.Empty(stage.Probe.Sink.Issued);
        HeldTaxi judged = Assert.IsType<HeldTaxi>(stage.Probe.Memos[Departure].HeldTaxi);
        Assert.Equal("W", GroundTrafficSaid.Taxiway(arrival, stage.Layout));

        arrival.Position = Crossing(stage, ("T", "S"));
        Assert.NotEqual("W", GroundTrafficSaid.Taxiway(arrival, stage.Layout));
        rule.Evaluate(stage.Probe.Scope(stage.Probe.World, stage.Now + 1));

        Assert.Equal("STBY traffic SWA taxiing southeast on W", Assert.Single(stage.Probe.Sink.Issued).Canonical);
        Assert.Equal(judged.Decision.Said, stage.Probe.Memos[Departure].HeldTaxi?.Decision.Said);
    }

    /// <summary>
    /// The memo shows the standby the core holds, for the request and destination it was judged for and unchanged while the core reuses
    /// it, the same one with the same words after the standby sent for it is refused, and none once the taxi is issued.
    /// </summary>
    [Fact]
    public void TaxiOut_TheMemoShowsTheStandbyTheCoreHolds_AfterARefusalToo_AndNoneAfterTheIssue()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = DepartureAtTS1(stage);
        AskedAt(departure, PilotPendingRequestKind.Taxi, stage.Now - 100);
        AircraftState arrival = At(stage, Arrival, ("W", "B"), ("U", "W"));
        Taxi(stage, arrival, "TAXI W U TE @29");
        stage.Probe.World.AddRange([departure, arrival]);
        var rule = new AnswerTaxiOutRule();

        rule.Evaluate(stage.Probe.Scope(stage.Probe.World, stage.Now));
        AiAircraftMemo memo = stage.Probe.Memos[Departure];
        HeldTaxi judged = Assert.IsType<HeldTaxi>(memo.HeldTaxi);
        Assert.Equal(
            (stage.Now - 100, TaxiDestination.ToRunway("30"), stage.Now),
            (judged.FirstRequestedAtSeconds, judged.To, judged.JudgedAtSeconds)
        );
        Assert.Equal([Arrival], judged.Decision.WaitsOn);
        Assert.Null(judged.Decision.NeverEnds);

        rule.Evaluate(stage.Probe.Scope(stage.Probe.World, stage.Now + 1));
        Assert.Equal(stage.Now, memo.HeldTaxi?.JudgedAtSeconds);
        Assert.True(IsStandby(Assert.IsType<AiCommandRequest>(memo.InFlight).Canonical));

        memo.Complete(success: false, stage.Now + 1);
        Assert.Equal(1, memo.Rejections);
        HeldTaxi kept = Assert.IsType<HeldTaxi>(memo.HeldTaxi);
        Assert.Equal(stage.Now, kept.JudgedAtSeconds);
        Assert.Equal(judged.Decision.Said, kept.Decision.Said);

        stage.Probe.World.Remove(arrival);
        Evaluate(stage, rule, EvaluationSeconds);
        Assert.Equal("TAXI T U W 30", stage.Probe.Sink.Issued[^1].Canonical);
        Assert.Null(memo.HeldTaxi);
        Assert.NotNull(memo.IssuedTaxi);
    }

    /// <summary>
    /// A taxi held for traffic on M2, then for a push that has reserved M2, which its words alone enter: the second standby is not
    /// remembered, and it drops the first.
    /// </summary>
    [Fact]
    public void TaxiIn_HeldForTrafficAndThenForAReservation_LeavesNoHeldTaxi()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewSfoStage();
        AircraftState asker = InboundOnAAtSfo(stage);
        TaxiInRequested(asker, SfoStandOverM5, stage.Now);
        AircraftState inbound = AtSfo(stage, Departure, ("M2", "B"), ("M2", "A"));
        Taxi(stage, inbound, "TAXI M2 @2-2");
        stage.Probe.World.Add(inbound);
        GroundReservation reservation = ReservedAtSfo(stage, asker, "M2", []);
        var rule = new AnswerTaxiInRule();

        Evaluate(stage, rule, 0);
        Assert.NotNull(stage.Probe.Memos[Arrival].HeldTaxi);

        stage.Probe.World.Remove(inbound);
        for (int second = 0; second < EvaluationSeconds; second++)
        {
            EvaluateReserved(stage, rule, EvaluationSeconds + second, reservation);
        }

        Assert.Null(stage.Probe.Memos[Arrival].HeldTaxi);
        Assert.True(IsStandby(Assert.Single(stage.Probe.Sink.Issued).Canonical));
        Assert.Contains(SecondBlocker, stage.Probe.Waits.Reach(new HashSet<string>(StringComparer.Ordinal) { Arrival }, [asker]));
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

    private Stage NewSfoStage()
    {
        AiPositionConfig ground = TestAiPositions.SfoGround(_zoa!);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground]);
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        AiTestFixture.Tick(engine, 1);
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("SFO") ?? throw new InvalidOperationException("SFO layout missing");
        return new Stage(engine, layout, new RuleProbe(engine, ground), engine.Scenario!.ElapsedSeconds);
    }

    private static AircraftState AtSfo(Stage stage, string callsign, (string A, string B) at, (string A, string B) toward)
    {
        AircraftState aircraft = At(stage, callsign, at, toward);
        aircraft.AirportId = "SFO";
        return aircraft;
    }

    private static AircraftState At(Stage stage, string callsign, (string A, string B) at, (string A, string B) toward) =>
        HoldingOnTheTaxiway(stage.Engine, stage.Layout, callsign, Crossing(stage, at), Crossing(stage, toward));

    private static LatLon Crossing(Stage stage, (string A, string B) taxiways) =>
        GroundNodeOf(stage.Layout.FindIntersectionNode(taxiways.A, taxiways.B), $"{taxiways.A}/{taxiways.B} intersection").Position;

    private static AircraftState DepartureAtTS1(Stage stage) => At(stage, Departure, ("T", "S1"), ("U", "T"));

    private static AircraftState ParkedOn15(Stage stage) => ParkedOn(stage, "SWA300", "15");

    private static AircraftState ParkedOn(Stage stage, string callsign, string standName)
    {
        GroundNode stand = GroundNodeOf(stage.Layout.FindParkingByName(standName), $"stand {standName}");
        LatLon ahead = GeoMath.ProjectPoint(stand.Position, stand.TrueHeading!.Value, 0.05);
        AircraftState parked = HoldingOnTheTaxiway(stage.Engine, stage.Layout, callsign, stand.Position, ahead);
        parked.Phases = new PhaseList();
        parked.Phases.Add(new AtParkingPhase());
        parked.Phases.Start(CommandDispatcher.BuildMinimalContext(parked, ActiveRunways.Empty, stage.Layout));
        parked.Ground.ParkingSpot = standName;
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

    /// <summary>The test's premise: the router's route for the aircraft drives U.</summary>
    private static void AssertAutoDrivesU(Stage stage, AircraftState aircraft, TaxiDestination to)
    {
        AiRuleScope scope = stage.Probe.Scope(stage.Probe.World, stage.Now);
        TaxiRoute? route = TaxiInstruction.PreviewAuto(scope, aircraft, stage.Layout, to);
        Assert.NotNull(route);
        List<string> driven = TaxiRouteFormatter.CleanTaxiwaySequence(route);
        Assert.True(driven.Contains("U"), $"the route to {to.Token} for {aircraft.Callsign} drives {string.Join(' ', driven)}");
    }
}
