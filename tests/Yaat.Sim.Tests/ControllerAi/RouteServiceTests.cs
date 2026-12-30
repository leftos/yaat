using Xunit;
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

    /// <summary>With runway 30 in use an arrival off W5 comes in over V and T: U is kept for the departures.</summary>
    [Fact]
    public void ArrivalOffW5_ComesInOverVAndT_NotAgainstTheDeparturesOnU()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState arrival = Holding(stage, Crossing(stage, "W", "W5"), Crossing(stage, "W", "B"));
        AiRuleScope scope = stage.ScopeOf(arrival);
        Assert.Equal("SFOW", RunwayInUse(scope)?.ConfigurationName);

        (_, WordedRoute worded) = Ask(new RouteService(scope), new TaxiGoal(null, "29"));

        Assert.Equal(["W", "V", "T", "TE"], worded.Taxiways);
    }

    [Theory]
    [InlineData("W5", "29", "W V T TE")]
    [InlineData("W4", "8", "V T TC")]
    [InlineData("W5", "1", "W V T S")]
    [InlineData("W5", "1A", "W V T S")]
    public void Runway30_ArrivalComesInWithTheFlow(string exit, string stand, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");

        (_, WordedRoute worded) = Ask(
            new RouteService(stage.ScopeOf(AtTheExitOf30(stage.Engine, stage.Layout, Asker, exit))),
            new TaxiGoal(null, stand)
        );

        Assert.Equal(expected, string.Join(' ', worded.Taxiways));
    }

    [Theory]
    [InlineData("W4", "RON9")]
    [InlineData("W5", "RON9")]
    [InlineData("W6", "RON9")]
    [InlineData("W7", "RON9")]
    [InlineData("W4", "RON10")]
    [InlineData("W5", "RON10")]
    [InlineData("W6", "RON10")]
    [InlineData("W7", "RON10")]
    public void Runway30_ArrivalToARemainOvernightStandOnU_ComesInOverVAndT(string exit, string stand)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");

        (RouteInMind found, WordedRoute worded) = Ask(
            new RouteService(stage.ScopeOf(AtTheExitOf30(stage.Engine, stage.Layout, Asker, exit))),
            new TaxiGoal(null, stand)
        );

        Assert.Equal(["V", "T"], worded.Taxiways.Where(name => name is "V" or "T"));
        IReadOnlySet<(int From, int To)> fromWOnU = TaxiFlow.StretchesOf(stage.Layout).Single(s => s.Known.Taxiway == "U").Costed.Moves;
        Assert.DoesNotContain(NodesOf(found.Route), fromWOnU.Contains);
        Assert.DoesNotContain(NodesOf(worded.Route), fromWOnU.Contains);
    }

    [Theory]
    [InlineData("W5", "1B", "W B S")]
    [InlineData("W5", "D", "W B S")]
    [InlineData("W5", "G", "W B S")]
    [InlineData("W5", "FDX4", "W B B5")]
    [InlineData("W5", "S5", "W B")]
    [InlineData("W3", "29", "W3 U TE")]
    [InlineData("W3", "8", "U TC")]
    [InlineData("W3", "RON9", "U")]
    [InlineData("W3", "15", "U T")]
    public void Runway30_ArrivalTheFlowDoesNotTurn_TakesTheRoutersRoute(string exit, string stand, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState arrival = AtTheExitOf30(stage.Engine, stage.Layout, Asker, exit);
        AiRuleScope scope = stage.ScopeOf(arrival);
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, arrival, stage.Layout, TaxiDestination.ToParking(stand))!;

        (RouteInMind found, WordedRoute worded) = Ask(new RouteService(scope), new TaxiGoal(null, stand));

        Assert.Equal(expected, string.Join(' ', worded.Taxiways));
        Assert.Equal(NodesOf(routers), NodesOf(found.Route));
    }

    /// <summary>An arrival clear of the runway stops past the bar, off any map node: the flow turns it as it does one on a node.</summary>
    [Theory]
    [InlineData("W5", 0, "29", "W V T TE")]
    [InlineData("W5", 5, "29", "W V T TE")]
    [InlineData("W5", 60, "29", "W V T TE")]
    [InlineData("W5", 100, "29", "W V T TE")]
    [InlineData("W6", 60, "29", "W V T TE")]
    [InlineData("W6", 100, "29", "W V T TE")]
    [InlineData("W4", 60, "8", "V T TC")]
    [InlineData("W4", 100, "8", "V T TC")]
    [InlineData("W5", 60, "RON9", "W V T U")]
    [InlineData("W5", 100, "RON9", "W V T U")]
    [InlineData("W5", 60, "1A", "W V T S")]
    [InlineData("W5", 100, "1A", "W V T S")]
    public void Runway30_ArrivalPastTheBar_ComesInWithTheFlow(string exit, int feet, string stand, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState arrival = PastTheBarOf30(stage.Engine, stage.Layout, Asker, (exit, feet));

        (RouteInMind found, WordedRoute worded) = Ask(new RouteService(stage.ScopeOf(arrival)), new TaxiGoal(null, stand));

        Assert.Equal(expected, string.Join(' ', worded.Taxiways));
        Assert.All(TaxiFlow.StretchesOf(stage.Layout), stretch => Assert.DoesNotContain(NodesOf(found.Route), stretch.Costed.Moves.Contains));
    }

    [Theory]
    [InlineData("W5", 60, "1B", "W B S")]
    [InlineData("W5", 100, "1B", "W B S")]
    [InlineData("W5", 60, "A", "W B S")]
    [InlineData("W5", 100, "A", "W B S")]
    [InlineData("W5", 60, "FDX4", "W B B5")]
    [InlineData("W5", 100, "FDX4", "W B B5")]
    [InlineData("W3", 60, "29", "W3 U TE")]
    [InlineData("W3", 100, "29", "W3 U TE")]
    [InlineData("W3", 60, "8", "U TC")]
    [InlineData("W3", 100, "8", "U TC")]
    [InlineData("W3", 60, "RON9", "U")]
    [InlineData("W3", 100, "RON9", "U")]
    [InlineData("W3", 0, "A", "W3 W B S")]
    [InlineData("W3", 60, "A", "W3 W B S")]
    [InlineData("W3", 100, "A", "W3 W B S")]
    [InlineData("W3", 0, "F", "W3 W B S")]
    [InlineData("W3", 60, "F", "W3 W B S")]
    [InlineData("W3", 100, "F", "W3 W B S")]
    [InlineData("W3", 0, "G", "W3 W B S")]
    [InlineData("W3", 60, "G", "W3 W B S")]
    [InlineData("W3", 100, "G", "W3 W B S")]
    [InlineData("W3", 0, "FDX4", "W3 W B B5")]
    [InlineData("W3", 60, "FDX4", "W3 W B B5")]
    [InlineData("W3", 100, "FDX4", "W3 W B B5")]
    [InlineData("W3", 0, "S5", "W3 W B")]
    [InlineData("W3", 60, "S5", "W3 W B")]
    [InlineData("W3", 100, "S5", "W3 W B")]
    public void Runway30_ArrivalPastTheBarTheFlowDoesNotTurn_TakesTheRoutersRoute(string exit, int feet, string stand, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState arrival = PastTheBarOf30(stage.Engine, stage.Layout, Asker, (exit, feet));
        AiRuleScope scope = stage.ScopeOf(arrival);
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, arrival, stage.Layout, TaxiDestination.ToParking(stand))!;

        (RouteInMind found, WordedRoute worded) = Ask(new RouteService(scope), new TaxiGoal(null, stand));

        Assert.Equal(expected, string.Join(' ', worded.Taxiways));
        Assert.Equal(NodesOf(routers).Where(move => move.From >= 0), NodesOf(found.Route).Where(move => move.From >= 0));
    }

    /// <summary>
    /// An aircraft standing mid-way along a taxiway drives on ahead: with the flow against it there, it is not sent back over the
    /// pavement it stands on, neither by the route found nor by the words for it.
    /// </summary>
    [Theory]
    [InlineData("past V on W", "29", "W B T TE")]
    [InlineData("past V on W", "8", "W U TC")]
    [InlineData("past B on W", "1A", "W U T S")]
    [InlineData("past B on W", "15", "W U T")]
    [InlineData("past spot 1 on U", "A", "T S")]
    [InlineData("past spot 1 on U", "G", "T S")]
    [InlineData("past spot 1 on U", "FDX4", "U T B B5")]
    [InlineData("past spot 1 on U", "S5", "U T B")]
    public void Runway30_AircraftMidWayAlongATaxiwayAgainstTheFlow_DrivesOnAhead(string place, string stand, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        (LatLon behind, LatLon before, LatLon toward) = place switch
        {
            "past V on W" => (Crossing(stage, "W", "V"), Crossing(stage, "W", "B"), Crossing(stage, "W", "U")),
            "past B on W" => (Crossing(stage, "W", "B"), Crossing(stage, "W", "U"), Crossing(stage, "W", "U")),
            "past spot 1 on U" => (stage.Layout.Nodes[13].Position, stage.Layout.Nodes[134].Position, Crossing(stage, "U", "T")),
            _ => throw new ArgumentOutOfRangeException(nameof(place), place, "no such place"),
        };
        var between = new LatLon((behind.Lat + before.Lat) / 2.0, (behind.Lon + before.Lon) / 2.0);
        AircraftState arrival = Holding(stage, between, toward);
        GroundEdge under = Assert.IsType<GroundEdge>(stage.Layout.FindMidEdgeTaxiStart(between));
        GroundNode ahead = under.Nodes.MinBy(node => GeoMath.DistanceNm(node.Position, toward))!;
        (int From, int To) back = (ahead.Id, under.OtherNode(ahead).Id);

        (RouteInMind found, WordedRoute worded) = Ask(new RouteService(stage.ScopeOf(arrival)), new TaxiGoal(null, stand));

        Assert.All(
            [found.Route, worded.Route],
            route =>
            {
                List<(int From, int To)> onTheMap = [.. NodesOf(route).Where(move => move.From >= 0)];
                Assert.Equal(ahead.Id, onTheMap[0].From);
                Assert.DoesNotContain(back, onTheMap);
            }
        );
        Assert.Equal(expected, string.Join(' ', worded.Taxiways));
    }

    /// <summary>An aircraft that stopped in the taxilane behind its stand taxies out with the flow, on the router's route.</summary>
    [Fact]
    public void Runway30_DepartureOffItsStandInTheTaxilane_TakesTheRoutersRoute()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        GroundNode inLane = GroundNodeOf(
            stage
                .Layout.GetNodesOnTaxiway("TE")
                .MinBy(node => GeoMath.DistanceNm(node.Position, GroundNodeOf(stage.Layout.FindParkingByName("29"), "stand 29").Position)),
            "TE behind stand 29"
        );
        LatLon mouth = Crossing(stage, "TE", "U");
        var towardU = new TrueHeading(GeoMath.BearingTo(inLane.Position, mouth));
        AircraftState departure = Holding(stage, GeoMath.ProjectPoint(inLane.Position, towardU, 40.0 / GeoMath.FeetPerNm), mouth);
        AiRuleScope scope = stage.ScopeOf(departure);
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, departure, stage.Layout, TaxiDestination.ToRunway("30"))!;

        (_, WordedRoute worded) = Ask(new RouteService(scope), ToRunway30);

        Assert.Equal(["U", "W"], worded.Taxiways.Where(name => name is "U" or "V" or "W" or "B"));
        Assert.Same(routers, TaxiFlow.FirstChoice(scope, departure, stage.Layout, routers));
    }

    /// <summary>V meets B where the stretch of B ends, so the way from W4 to the north stands drives none of it.</summary>
    [Fact]
    public void Runway30_ArrivalOffW4ToANorthStand_TakesTheRoutersRouteOverVAndB_ChargedNothing()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState arrival = AtTheExitOf30(stage.Engine, stage.Layout, Asker, "W4");
        AiRuleScope scope = stage.ScopeOf(arrival);
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, arrival, stage.Layout, TaxiDestination.ToParking("D"))!;

        (RouteInMind found, WordedRoute worded) = Ask(new RouteService(scope), new TaxiGoal(null, "D"));

        Assert.Equal(["V", "B", "S"], worded.Taxiways);
        Assert.Equal(NodesOf(routers), NodesOf(found.Route));
        Assert.All(TaxiFlow.StretchesOf(stage.Layout), stretch => Assert.DoesNotContain(NodesOf(found.Route), stretch.Costed.Moves.Contains));
    }

    [Theory]
    [InlineData("30", "W V T TE")]
    [InlineData("28R", "W U TE")]
    [InlineData("12", "W U TE")]
    public void RunwaySetForTheSession_SetsTheFlow(string runway, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStageWith("OAK", runway);
        AiRuleScope scope = stage.ScopeOf(AtTheExitOf30(stage.Engine, stage.Layout, Asker, "W5"));
        Assert.Equal((null, runway), (RunwayInUse(scope)?.ConfigurationName, RunwayInUse(scope)?.PrimaryDepartureRunway));

        (_, WordedRoute worded) = Ask(new RouteService(scope), new TaxiGoal(null, "29"));

        Assert.Equal(expected, string.Join(' ', worded.Taxiways));
    }

    [Fact]
    public void Runway30ByTheGenericRule_SetsTheFlow()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        stage.Engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 310, Speed = 12 }] };
        AiRuleScope scope = WithoutRunwayKnowledge(stage.ScopeOf(AtTheExitOf30(stage.Engine, stage.Layout, Asker, "W5")));
        Assert.Equal((null, "30"), (RunwayInUse(scope)?.ConfigurationName, RunwayInUse(scope)?.PrimaryDepartureRunway));

        (_, WordedRoute worded) = Ask(new RouteService(scope), new TaxiGoal(null, "29"));

        Assert.Equal(["W", "V", "T", "TE"], worded.Taxiways);
    }

    [Theory]
    [InlineData("29", "TE U W")]
    [InlineData("8", "TC U W")]
    [InlineData("15", "T U W")]
    [InlineData("5", "S T U W")]
    [InlineData("1A", "S T U W")]
    [InlineData("RON9", "U W")]
    [InlineData("1C", "S B W")]
    public void Runway30_DepartureTaxiesWithTheFlow_OnTheRoutersRouteWithNoSecondSearch(string stand, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState departure = ParkedOn(stage, stand);
        AiRuleScope scope = stage.ScopeOf(departure);
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, departure, stage.Layout, TaxiDestination.ToRunway("30"))!;

        (RouteInMind found, WordedRoute worded) = Ask(new RouteService(scope), ToRunway30);

        Assert.Equal(expected, string.Join(' ', worded.Taxiways));
        Assert.Equal(NodesOf(routers), NodesOf(found.Route));
        Assert.Same(routers, TaxiFlow.FirstChoice(scope, departure, stage.Layout, routers));
    }

    [Fact]
    public void Runway30_FromTheRampBehindRon10_TakesTheRoutersRoute()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        GroundNode stand = GroundNodeOf(stage.Layout.FindParkingByName("RON10"), "stand RON10");
        var back = new TrueHeading(stand.TrueHeading!.Value.Degrees + 180.0);
        LatLon behind = GeoMath.ProjectPoint(stand.Position, back, 250.0 / GeoMath.FeetPerNm);
        AircraftState arrival = Holding(stage, behind, GeoMath.ProjectPoint(stand.Position, back, 500.0 / GeoMath.FeetPerNm));
        AiRuleScope scope = stage.ScopeOf(arrival);
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, arrival, stage.Layout, TaxiDestination.ToParking("26"))!;

        RouteInMind found = new RouteService(scope).Find(Question(new TaxiGoal(null, "26")))!;

        Assert.Equal(NodesOf(routers), NodesOf(found.Route));
    }

    [Fact]
    public void Runway30_RerouteClearOfV_StillComesInOverU()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        var service = new RouteService(stage.ScopeOf(AtTheExitOf30(stage.Engine, stage.Layout, Asker, "W5")));
        var toStand29 = new TaxiGoal(null, "29");
        (RouteInMind found, WordedRoute first) = Ask(service, toStand29);
        HashSet<(int From, int To)> onV =
        [
            .. service.RouteOf(found.Ticket).Segments.Where(s => s.Edge.Edge.MatchesTaxiway("V")).Select(s => (s.FromNodeId, s.ToNodeId)),
        ];

        RouteInMind reroute = service.Find(new RouteQuery(Asker, toStand29, onV, first.Ticket))!;

        Assert.Equal(["W", "V", "T", "TE"], first.Taxiways);
        Assert.Equal(["W", "U", "TE"], service.Word(reroute)!.Taxiways);
    }

    [Fact]
    public void Runway30_APersonsTaxiAuto_StillComesInOverU()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("OAK");
        AircraftState arrival = Holding(stage, Crossing(stage, "W", "W5"), Crossing(stage, "W", "B"));

        CommandResult result = stage.Engine.SendCommand(Asker, "TAXIAUTO @29");

        Assert.True(result.Success, result.Message);
        Assert.Equal(["W", "U", "TE"], TaxiRouteFormatter.CleanTaxiwaySequence(arrival.Ground.AssignedTaxiRoute!));
    }

    private static RunwayUseDecision? RunwayInUse(AiRuleScope scope) => scope.Tick.RunwayInUse.For("OAK", scope.Tick, scope.Position.PositionId);

    /// <summary>The scope with the runway in use left to the generic rule: no facility says how it picks one.</summary>
    private static AiRuleScope WithoutRunwayKnowledge(AiRuleScope scope)
    {
        AiTickContext tick = scope.Tick;
        return new AiRuleScope
        {
            Tick = new AiTickContext
            {
                Snapshot = tick.Snapshot,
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
                RunwayInUse = new RunwayInUseState(_ => null),
                Coordination = tick.Coordination,
            },
            Position = scope.Position,
            Jurisdiction = scope.Jurisdiction,
            Memos = scope.Memos,
            Pacing = scope.Pacing,
            Waits = scope.Waits,
        };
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

    private Stage NewStage(string airport) => NewStageWith(airport, null);

    private Stage NewStageWith(string airport, string? runwayInUse)
    {
        AiPositionConfig ground = (airport == "OAK") ? TestAiPositions.OakGround(_zoa!) : TestAiPositions.SfoGround(_zoa!);
        SimulationEngine engine = AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak,
            _zoa!,
            7,
            [ground],
            runwayInUse,
            position => new ObserverBrain(position)
        );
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
