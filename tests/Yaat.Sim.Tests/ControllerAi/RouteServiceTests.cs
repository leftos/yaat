using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>The core's questions about taxi routes, answered over the router and the wording on the real OAK and SFO layouts.</summary>
public class RouteServiceTests
{
    private const string Asker = "SWA200";
    private static readonly TaxiGoal ToRunway30 = new("30", null);
    private static readonly IReadOnlySet<(int From, int To)> NothingForbidden = new HashSet<(int From, int To)>();

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public RouteServiceTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void DepartureOnAStand_GetsTheRouteOfTheWordsAControllerSays()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState departure = ParkedOn(stage, "15");
        AiRuleScope scope = stage.ScopeOf(departure);
        ExplicitTaxi said = WordsOf(scope, departure, stage.Layout, TaxiDestination.ToRunway("30"));

        (RouteInMind found, WordedRoute worded) = Ask(new RouteService(scope), ToRunway30);

        Assert.Equal(said.Canonical, $"TAXI {string.Join(' ', worded.Taxiways)} 30");
        Assert.NotEmpty(worded.Taxiways);
        Assert.Equal(NodesOf(said.Resolved), NodesOf(worded.Route));
        Assert.NotEqual(found.Ticket, worded.Ticket);
        Assert.Equal(0, worded.Route.LegsDriven);
        LatLon endOfFirstLeg = said.Resolved.Segments[0].Edge.ToNode.Position;
        Assert.Equal(GeoMath.DistanceNm(departure.Position, endOfFirstLeg) * GeoMath.FeetPerNm, worded.Route.LegLeftFt);
        Assert.Contains(worded.Route.Bars, bar => bar.Bar.Kind == BarKind.DepartureRunway);
        Assert.False(worded.AgainstTheFlow);
        Assert.Empty(worded.AvoidedTaxiways);
        double leavesRadians = said.Resolved.Segments[0].Edge.DepartureBearing * Math.PI / 180.0;
        Assert.Equal(Math.Sin(leavesRadians), worded.LeavesToward!.Value.East, 1e-12);
        Assert.Equal(Math.Cos(leavesRadians), worded.LeavesToward.Value.North, 1e-12);
    }

    [Fact]
    public void AircraftAtItsOwnDepartureBar_GetsARouteWithNoLegs()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState departure = Holding(stage, Crossing(stage, "T", "S1"), Crossing(stage, "U", "T"));
        AiRuleScope scope = stage.ScopeOf(departure);
        TaxiRoute toTheBar = TaxiInstruction.PreviewAuto(scope, departure, stage.Layout, TaxiDestination.ToRunway("30"))!;
        DirectionalEdge last = toTheBar.Segments[^1].Edge;
        departure.Position = last.ToNode.Position;
        departure.TrueHeading = new TrueHeading(GeoMath.BearingTo(last.FromNode.Position, last.ToNode.Position));

        (RouteInMind found, WordedRoute worded) = Ask(new RouteService(scope), ToRunway30);

        Assert.All([found.Route, worded.Route], AssertNoLegs);
        Assert.Empty(worded.Taxiways);
        Assert.Null(worded.LeavesToward);

        static void AssertNoLegs(FieldRoute route)
        {
            Assert.Empty(route.Legs);
            Assert.Empty(route.Bars);
            Assert.Equal((0, 0.0, null), (route.LegsDriven, route.DrivenFt, route.LegLeftFt));
        }
    }

    [Fact]
    public void AircraftWithNoLayout_GetsNoRoute()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        // Half Moon Bay's ground is not drawn in the test data.
        var elsewhere = new AircraftState
        {
            Callsign = Asker,
            AircraftType = "C172",
            Position = new LatLon(37.5134, -122.5011),
            IsOnGround = true,
            AirportId = "KHAF",
        };
        AiRuleScope scope = stage.ScopeOf(elsewhere);
        Assert.Null(scope.Tick.LayoutFor(elsewhere));

        Assert.Null(new RouteService(scope).Find(Question(ToRunway30)));
    }

    /// <summary>
    /// From runway 1L just past M, facing H, the router reaches stand 2-2B, and the words for its route stop short of the stand on H.
    /// </summary>
    [Fact]
    public void WordsThatEndElsewhere_AreNone()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("SFO");
        AircraftState arrival = Holding(stage, Crossing(stage, "M", "RWY01L/19R"), Crossing(stage, "H", "RWY01L/19R"));
        arrival.Position = GeoMath.ProjectPoint(arrival.Position, arrival.TrueHeading, 120.0 / GeoMath.FeetPerNm);
        var service = new RouteService(stage.ScopeOf(arrival));

        RouteInMind? found = service.Find(Question(new TaxiGoal(null, "2-2B")));

        Assert.NotNull(found);
        Assert.Equal(stage.Layout.FindParkingByName("2-2B")!.Id, found.Route.Legs[^1].To);
        Assert.Null(service.Word(found));
    }

    [Fact]
    public void RerouteByTicket_RunsBetweenTheSameEnds_AndAvoidsTheForbiddenLeg()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState departure = Holding(stage, Crossing(stage, "T", "S1"), Crossing(stage, "U", "T"));
        var service = new RouteService(stage.ScopeOf(departure));
        (_, WordedRoute first) = Ask(service, ToRunway30);
        RouteLeg middle = first.Route.Legs[first.Route.Legs.Count / 2];
        var forbidden = new HashSet<(int From, int To)> { (middle.From, middle.To) };

        RouteInMind? reroute = service.Find(new RouteQuery(Asker, ToRunway30, forbidden, first.Ticket));

        Assert.NotNull(reroute);
        Assert.Equal((first.Route.Legs[0].From, first.Route.Legs[^1].To), (reroute.Route.Legs[0].From, reroute.Route.Legs[^1].To));
        Assert.DoesNotContain((middle.From, middle.To), NodesOf(reroute.Route));
    }

    /// <summary>
    /// SFO's sidecar makes M1 one-way into the Terminal 1 ramp. A departure off B2 leaves on M2; kept off M2, it goes out against M1.
    /// </summary>
    [Fact]
    public void RouteOutOnM1AtSfo_IsAgainstTheFlow()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("SFO");
        AircraftState departure = ParkedOn(stage, "B2");
        AiRuleScope scope = stage.ScopeOf(departure);
        var service = new RouteService(scope);
        var toRunway28L = new TaxiGoal("28L", null);
        ExplicitTaxi outOnM2 = WordsOf(scope, departure, stage.Layout, TaxiDestination.ToRunway("28L"));
        HashSet<(int From, int To)> onM2 =
        [
            .. outOnM2
                .Resolved.Segments.Where(segment => segment.Edge.Edge.MatchesTaxiway("M2"))
                .Select(segment => (segment.FromNodeId, segment.ToNodeId)),
        ];

        (_, WordedRoute first) = Ask(service, toRunway28L);
        RouteInMind? found = service.Find(new RouteQuery(Asker, toRunway28L, onM2, first.Ticket));
        WordedRoute? reroute = (found is null) ? null : service.Word(found);

        Assert.Contains("M2", first.Taxiways);
        Assert.False(first.AgainstTheFlow);
        Assert.NotNull(reroute);
        Assert.Contains("M1", reroute.Taxiways);
        Assert.DoesNotContain("M2", reroute.Taxiways);
        Assert.True(reroute.AgainstTheFlow);
    }

    /// <summary>OAK's sidecar avoids S. One standing on S just short of B drives it to B, and is not told so.</summary>
    [Fact]
    public void RouteOverSAtOak_NamesSAsAvoided_ThoughTheWordsLeaveItOut()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        GroundNode junction = GroundNodeOf(stage.Layout.FindIntersectionNode("S", "B"), "S/B intersection");
        GroundNode along = junction.Edges.OfType<GroundEdge>().First(edge => edge.MatchesTaxiway("S")).OtherNode(junction);
        var back = new TrueHeading(GeoMath.BearingTo(junction.Position, along.Position));
        AircraftState departure = Holding(stage, GeoMath.ProjectPoint(junction.Position, back, 300.0 / GeoMath.FeetPerNm), junction.Position);

        (_, WordedRoute worded) = Ask(new RouteService(stage.ScopeOf(departure)), new TaxiGoal("28R", null));

        Assert.Equal(["B"], worded.Taxiways);
        Assert.Equal(["S"], worded.AvoidedTaxiways);
    }

    [Fact]
    public void QuestionsThatNameNoRouteOfTheAircraft_AreRefused()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState departure = ParkedOn(stage, "15");
        var service = new RouteService(stage.ScopeOf(departure));
        RouteInMind found = service.Find(Question(ToRunway30))!;
        var forbidden = new HashSet<(int From, int To)> { (1, 2) };

        Assert.Throws<ArgumentException>(() => service.Find(new RouteQuery(Asker, ToRunway30, forbidden, null)));
        Assert.Throws<ArgumentException>(() => service.Find(new RouteQuery(Asker, ToRunway30, forbidden, found.Ticket + 1)));
        Assert.Throws<ArgumentException>(() => service.Find(new RouteQuery("N9ZZ", ToRunway30, forbidden, found.Ticket)));
        Assert.Throws<ArgumentException>(() => service.Word(found with { Ticket = 0 }));
    }

    [Fact]
    public void RerouteToAnotherGoalThanTheEarlierRoutes_IsRefused()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState departure = ParkedOn(stage, "15");
        var service = new RouteService(stage.ScopeOf(departure));
        (RouteInMind found, WordedRoute worded) = Ask(service, ToRunway30);

        Assert.All(
            [found.Ticket, worded.Ticket],
            ticket => Assert.Throws<ArgumentException>(() => service.Find(new RouteQuery(Asker, new TaxiGoal("28R", null), NothingForbidden, ticket)))
        );
    }

    [Fact]
    public void TicketsOfAnotherService_AreRefused_AndNeverRepeat()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState departure = ParkedOn(stage, "15");
        AiRuleScope scope = stage.ScopeOf(departure);
        var earlier = new RouteService(scope);
        var later = new RouteService(scope);

        RouteInMind first = earlier.Find(Question(ToRunway30))!;
        RouteInMind second = later.Find(Question(ToRunway30))!;

        Assert.NotEqual(first.Ticket, second.Ticket);
        Assert.Throws<ArgumentException>(() => later.Find(new RouteQuery(Asker, ToRunway30, NothingForbidden, first.Ticket)));
        Assert.Throws<ArgumentException>(() => later.Word(first));
    }

    [Fact]
    public void RouteThatIsNotTheOneGivenWithItsTicket_IsNotPutIntoWords()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState departure = ParkedOn(stage, "15");
        var service = new RouteService(stage.ScopeOf(departure));
        (RouteInMind found, WordedRoute worded) = Ask(service, ToRunway30);

        Assert.Throws<ArgumentException>(() => service.Word(found with { Route = worded.Route }));
        Assert.NotNull(service.Word(new RouteInMind(worded.Ticket, worded.Route)));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("30", "15")]
    public void GoalThatIsNotExactlyOneOfRunwayEndAndStand_IsRefused(string? runwayEnd, string? stand)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        var service = new RouteService(stage.ScopeOf(ParkedOn(stage, "15")));

        Assert.Throws<ArgumentException>(() => service.Find(Question(new TaxiGoal(runwayEnd, stand))));
    }

    [Fact]
    public void AircraftNotInTheTick_GetsNoRoute()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        var service = new RouteService(stage.ScopeOf(ParkedOn(stage, "15")));

        Assert.Null(service.Find(new RouteQuery("N9ZZ", ToRunway30, NothingForbidden, null)));
    }

    private static RouteQuery Question(TaxiGoal goal) => new(Asker, goal, NothingForbidden, null);

    private static (RouteInMind Found, WordedRoute Worded) Ask(RouteService service, TaxiGoal goal)
    {
        RouteInMind? found = service.Find(Question(goal));
        Assert.NotNull(found);
        WordedRoute? worded = service.Word(found);
        Assert.NotNull(worded);
        return (found, worded);
    }

    private static ExplicitTaxi WordsOf(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, TaxiDestination to)
    {
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, aircraft, layout, to)!;
        return TaxiInstruction.For(scope, aircraft, layout, new PlannedTaxi(routers, to))!;
    }

    private static IEnumerable<(int From, int To)> NodesOf(TaxiRoute route) =>
        route.Segments.Select(segment => (segment.FromNodeId, segment.ToNodeId));

    private static IEnumerable<(int From, int To)> NodesOf(FieldRoute route) => route.Legs.Select(leg => (leg.From, leg.To));

    /// <summary>An airport's Ground over a real engine.</summary>
    private sealed record Stage(string Airport, SimulationEngine Engine, AirportGroundLayout Layout, AiPositionConfig Ground)
    {
        public AiRuleScope ScopeOf(AircraftState aircraft) => new RuleProbe(Engine, Ground).Scope([aircraft], Engine.Scenario!.ElapsedSeconds);
    }

    private Stage NewStage(string airport)
    {
        AiPositionConfig ground = (airport == "OAK") ? TestAiPositions.OakGround(_zoa!) : TestAiPositions.SfoGround(_zoa!);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground]);
        return new Stage(airport, engine, new TestAirportGroundData().GetLayout(airport)!, ground);
    }

    private static LatLon Crossing(Stage stage, string a, string b) =>
        GroundNodeOf(stage.Layout.FindIntersectionNode(a, b), $"{a}/{b} intersection").Position;

    private static AircraftState Holding(Stage stage, LatLon at, LatLon toward)
    {
        AircraftState aircraft = HoldingOnTheTaxiway(stage.Engine, stage.Layout, Asker, at, toward);
        aircraft.AirportId = stage.Airport;
        return aircraft;
    }

    private static AircraftState ParkedOn(Stage stage, string standName)
    {
        GroundNode stand = GroundNodeOf(stage.Layout.FindParkingByName(standName), $"stand {standName}");
        AircraftState parked = Holding(stage, stand.Position, GeoMath.ProjectPoint(stand.Position, stand.TrueHeading!.Value, 0.05));
        parked.Phases = new PhaseList();
        parked.Phases.Add(new AtParkingPhase());
        parked.Phases.Start(CommandDispatcher.BuildMinimalContext(parked, ActiveRunways.Empty, stage.Layout));
        parked.Ground.ParkingSpot = standName;
        return parked;
    }
}
