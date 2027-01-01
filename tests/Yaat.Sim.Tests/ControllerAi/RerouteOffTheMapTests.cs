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

/// <summary>
/// AI Ground's routes for an aircraft that stands off the map's nodes at OAK, runway 30 in use: a reroute from where it stands, and the
/// first choice of an aircraft the router would turn about.
/// </summary>
public class RerouteOffTheMapTests
{
    private const string Asker = "SWA200";
    private const string Departure = "SWA300";

    /// <summary>A stretch this long has room to stand in the middle of it, farther from both its nodes than a node's reach, feet.</summary>
    private const double RoomBetweenNodesFt = 35.0;

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public RerouteOffTheMapTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData(0, "29")]
    [InlineData(60, "29")]
    [InlineData(60, "8")]
    public void ArrivalOffW5_RerouteStartsWhereItStands(int feet, string stand)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState arrival = PastTheBarOf30(stage.Engine, stage.Layout, Asker, ("W5", feet));

        AssertRerouted(stage, arrival, stand, feet > 0);
    }

    [Theory]
    [InlineData("28R", "G", "GA7")]
    [InlineData("28R", "E", "GA7")]
    [InlineData("28R", "J", "GA7")]
    [InlineData("28L", "G", "GA7")]
    [InlineData("28L", "H", "GA7")]
    public void ArrivalJustClearOfANorthRunway_RerouteStartsWhereItStands(string runway, string exit, string stand)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState arrival = ClearOfTheNorthRunway(stage, runway, exit);
        (_, WordedRoute first) = Ask(new RouteService(stage.ScopeOf(arrival)), new TaxiGoal(null, stand));
        Assert.True(first.Route.Legs[0].From < 0, $"the first route starts on node {first.Route.Legs[0].From}");

        AssertRerouted(stage, arrival, stand, true);
    }

    /// <summary>
    /// The only way left, once C east of the fillet is forbidden, is back along C: no straight edge lies under an aircraft on a fillet, and
    /// the leg from it would hide that the way turns it about.
    /// </summary>
    [Fact]
    public void ArrivalHalfwayRoundAFillet_IsNotReroutedByTurningItAbout()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        (AircraftState arrival, GroundNode onC) = HalfwayRoundTheFilletFromGOntoCEastward(stage);
        var service = new RouteService(stage.ScopeOf(arrival));
        var goal = new TaxiGoal(null, "KAI1");
        (_, WordedRoute first) = Ask(service, goal);
        GroundNode east = GroundNodeOf(
            onC.Edges.OfType<GroundEdge>().Select(edge => edge.OtherNode(onC)).MaxBy(node => node.Position.Lon),
            $"C east of node {onC.Id}"
        );
        Assert.Contains((onC.Id, east.Id), first.Route.Legs.Select(leg => (leg.From, leg.To)));

        RouteInMind? reroute = service.Find(new RouteQuery(Asker, goal, new HashSet<(int From, int To)> { (onC.Id, east.Id) }, first.Ticket));

        Assert.Null(reroute);
    }

    /// <summary>
    /// Nearer the node ahead than the node behind, the held push's route starts on the node ahead with no leg to it: it still may not
    /// drive back over the pavement, so it is judged on the first choice's route.
    /// </summary>
    [Fact]
    public void AircraftNearerTheEndAhead_TheHeldPushJudgesTheFirstChoicesRoute()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        LatLon pastV = Crossing(stage, "W", "V");
        LatLon atB = Crossing(stage, "W", "B");
        GroundEdge under = stage.Layout.FindMidEdgeTaxiStart(new LatLon((pastV.Lat + atB.Lat) / 2.0, (pastV.Lon + atB.Lon) / 2.0))!;
        LatLon onward = Crossing(stage, "W", "U");
        GroundNode[] ends = [.. under.Nodes.OrderBy(node => GeoMath.DistanceNm(node.Position, onward))];
        LatLon ahead = ends[0].Position;
        LatLon behind = ends[1].Position;
        var at = new LatLon((behind.Lat + (3.0 * ahead.Lat)) / 4.0, (behind.Lon + (3.0 * ahead.Lon)) / 4.0);
        AircraftState arrival = Holding(stage, Asker, at, onward);
        AiRuleScope scope = stage.ScopeOf(arrival);

        TaxiRoute first = FirstChoiceOf(scope, arrival, TaxiDestination.ToParking("29"));
        TaxiRoute held = ReservedTaxiHold.RouteToParking(scope, arrival, stage.Layout, "29")!;

        Assert.Equal(["W", "B", "T", "TE"], TaxiRouteFormatter.CleanTaxiwaySequence(held));
        Assert.Equal(NodesOf(first).Where(move => move.From >= 0), NodesOf(held).Where(move => move.From >= 0));
    }

    /// <summary>
    /// With runway 28R in use the flow leaves the router's route, which turns a light type about from the end behind it. A reroute of it
    /// sets out from the end ahead.
    /// </summary>
    [Fact]
    public void RerouteOfARouteThatStartsAtTheEndBehind_SetsOutFromTheEndAhead()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage("28R");
        AircraftState arrival = LightTypeMidWayOnW(stage);
        var service = new RouteService(stage.ScopeOf(arrival));
        var goal = new TaxiGoal(null, "29");
        (_, WordedRoute first) = Ask(service, goal);
        GroundEdge under = stage.Layout.FindMidEdgeTaxiStart(arrival.Position)!;
        GroundNode behind = under.Nodes.MinBy(node => GeoMath.DistanceNm(node.Position, Crossing(stage, "W", "U")))!;
        Assert.Equal(behind.Id, first.Route.Legs[0].To);
        TaxiRouteSegment onU = service.RouteOf(first.Ticket).Segments.First(segment => segment.Edge.Edge.MatchesTaxiway("U"));

        RouteInMind? reroute = service.Find(
            new RouteQuery(Asker, goal, new HashSet<(int From, int To)> { (onU.FromNodeId, onU.ToNodeId) }, first.Ticket)
        );

        Assert.NotNull(reroute);
        Assert.Equal(under.OtherNodeId(behind.Id), service.RouteOf(reroute.Ticket).Segments[0].ToNodeId);
    }

    /// <summary>A stand's tug turns the aircraft, so the flow's route is kept though it turns the aircraft about.</summary>
    [Fact]
    public void AircraftOnAStand_TakesTheFlowsRouteThoughItTurnsItAbout()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState parked = Holding(stage, Asker, stage.Layout.Nodes[691].Position, stage.Layout.Nodes[693].Position);
        parked.Phases = new PhaseList();
        parked.Phases.Add(new AtParkingPhase());
        parked.Phases.Start(CommandDispatcher.BuildMinimalContext(parked, ActiveRunways.Empty, stage.Layout));

        (_, WordedRoute worded) = Ask(new RouteService(stage.ScopeOf(parked)), new TaxiGoal(null, "15"));

        Assert.Equal(["W", "V", "T"], worded.Taxiways);
    }

    /// <summary>The router starts a light type's route at the end of the edge behind it, to turn it about; the flow need not.</summary>
    [Fact]
    public void LightTypeMidWayOnW_TheFirstChoiceDrivesOnAhead()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState arrival = LightTypeMidWayOnW(stage);

        (_, WordedRoute worded) = Ask(new RouteService(stage.ScopeOf(arrival)), new TaxiGoal(null, "29"));

        Assert.Equal(["W", "V", "T", "TE"], worded.Taxiways);
    }

    [Fact]
    public void AircraftOnTheNodeWhereWMeetsU_TheFlowDoesNotTurnItAbout()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        AircraftState departure = Holding(stage, Asker, stage.Layout.Nodes[691].Position, stage.Layout.Nodes[693].Position);
        AiRuleScope scope = stage.ScopeOf(departure);
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, departure, stage.Layout, TaxiDestination.ToParking("15"))!;

        (RouteInMind found, WordedRoute worded) = Ask(new RouteService(scope), new TaxiGoal(null, "15"));

        Assert.Equal(["W", "U", "T"], worded.Taxiways);
        Assert.Equal(NodesOf(routers), found.Route.Legs.Select(leg => (leg.From, leg.To)));
    }

    /// <summary>The only other way is back over the pavement the aircraft stands on: no reroute, and AI Ground stands it by.</summary>
    [Theory]
    [InlineData("A")]
    [InlineData("FDX4")]
    public void AircraftMidWayWithNoOtherWayAhead_IsNotReroutedBack(string stand)
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        // Past spot 1 on U, facing T: U has no other way out of the node ahead.
        LatLon behind = stage.Layout.Nodes[13].Position;
        LatLon before = stage.Layout.Nodes[134].Position;
        var between = new LatLon((behind.Lat + before.Lat) / 2.0, (behind.Lon + before.Lon) / 2.0);
        AircraftState arrival = Holding(stage, Asker, between, Crossing(stage, "U", "T"));
        var service = new RouteService(stage.ScopeOf(arrival));
        var goal = new TaxiGoal(null, stand);
        (_, WordedRoute first) = Ask(service, goal);
        RouteLeg ahead = first.Route.Legs[1];

        RouteInMind? reroute = service.Find(new RouteQuery(Asker, goal, new HashSet<(int From, int To)> { (ahead.From, ahead.To) }, first.Ticket));

        Assert.Null(reroute);
    }

    /// <summary>An arrival off W5 with a departure head-on on its way in: it is told another way, not to stand by.</summary>
    [Fact]
    public void TaxiIn_OffW5_WithADepartureHeadOn_IsReroutedFromWhereItStands()
    {
        if (_zoa is null)
        {
            return;
        }

        Stage stage = NewStage();
        // Between two of W5's own nodes past the bar, facing along it: the straight run from the bar to W leaves the taxiway.
        LatLon behind = stage.Layout.Nodes[110].Position;
        LatLon onward = stage.Layout.Nodes[111].Position;
        AircraftState arrival = Holding(stage, Asker, new LatLon((behind.Lat + onward.Lat) / 2.0, (behind.Lon + onward.Lon) / 2.0), onward);
        arrival.Phases = new PhaseList();
        arrival.Phases.Add(new HoldingAfterExitPhase());
        arrival.Phases.Start(CommandDispatcher.BuildMinimalContext(arrival, ActiveRunways.Empty, stage.Layout));
        AircraftState departure = Holding(stage, Departure, Crossing(stage, "V", "T"), Crossing(stage, "W", "V"));
        CommandIsAccepted(stage, departure, "TAXI V W 30");
        TaxiInRequested(arrival, "29", stage.Engine.Scenario!.ElapsedSeconds);
        var probe = new RuleProbe(stage.Engine, stage.Ground);
        probe.World.AddRange([arrival, departure]);
        var rule = new AnswerTaxiInRule();

        for (int second = 0; second < 40; second++)
        {
            rule.Evaluate(probe.Scope(probe.World, stage.Engine.Scenario!.ElapsedSeconds + second));
            DispatchStandby(stage.Engine, probe);
        }

        Assert.Equal("TAXI W U TE @29", Assert.Single(probe.Sink.Issued).Canonical);
    }

    private static void CommandIsAccepted(Stage stage, AircraftState aircraft, string command)
    {
        CommandResult result = stage.Engine.SendCommand(aircraft.Callsign, command);
        Assert.True(result.Success, $"{aircraft.Callsign} {command}: {result.Message}");
    }

    /// <summary>
    /// A leg in the middle of the first route is forbidden: the reroute exists, never takes it, ends where the first one does and begins
    /// with the leg from where the aircraft stands.
    /// </summary>
    private static void AssertRerouted(Stage stage, AircraftState arrival, string stand, bool offTheMap)
    {
        var service = new RouteService(stage.ScopeOf(arrival));
        var goal = new TaxiGoal(null, stand);
        (_, WordedRoute first) = Ask(service, goal);
        RouteLeg middle = first.Route.Legs[first.Route.Legs.Count / 2];
        var forbidden = new HashSet<(int From, int To)> { (middle.From, middle.To) };

        RouteInMind? reroute = service.Find(new RouteQuery(Asker, goal, forbidden, first.Ticket));

        Assert.NotNull(reroute);
        Assert.DoesNotContain((middle.From, middle.To), reroute.Route.Legs.Select(leg => (leg.From, leg.To)));
        Assert.Equal(first.Route.Legs[^1].To, reroute.Route.Legs[^1].To);
        TaxiRouteSegment leg = service.RouteOf(reroute.Ticket).Segments[0];
        RouteLeg started = first.Route.Legs[0];
        int startsAt = (started.From < 0) ? started.To : started.From;
        if (offTheMap)
        {
            Assert.True(leg.FromNodeId < 0, $"the reroute starts on node {leg.FromNodeId}, with no leg to it");
            Assert.Equal(arrival.Position, leg.Edge.FromNode.Position);
            Assert.Equal(startsAt, leg.ToNodeId);
        }
        else
        {
            // The aircraft stands on the bar's own node: there is no leg to put back.
            Assert.Equal(startsAt, leg.FromNodeId);
        }
    }

    /// <summary>A C172 holding halfway between where W meets U and where it meets B, facing B.</summary>
    private static AircraftState LightTypeMidWayOnW(Stage stage)
    {
        LatLon behind = Crossing(stage, "W", "U");
        LatLon ahead = Crossing(stage, "W", "B");
        AircraftState aircraft = Holding(stage, Asker, new LatLon((behind.Lat + ahead.Lat) / 2.0, (behind.Lon + ahead.Lon) / 2.0), ahead);
        aircraft.AircraftType = "C172";
        return aircraft;
    }

    /// <summary>
    /// A B738 halfway round the fillet that leaves G at runway 28R's northern bar eastward onto C, facing along it, and the node the fillet
    /// ends on.
    /// </summary>
    private static (AircraftState Arrival, GroundNode OnC) HalfwayRoundTheFilletFromGOntoCEastward(Stage stage)
    {
        GroundNode bar = GroundNodeOf(
            stage.Layout.GetRunwayHoldShortNodes("28R").Where(node => node.Edges.Any(edge => edge.MatchesTaxiway("G"))).MaxBy(n => n.Position.Lat),
            "runway 28R bar on G"
        );
        GroundNode from = NorthOf(bar, bar, "G");
        GroundArc fillet = from.Edges.OfType<GroundArc>().Single(arc => arc.OtherNode(from).Position.Lon > from.Position.Lon);
        LatLon start = fillet.Nodes[0].Position;
        LatLon end = fillet.Nodes[1].Position;
        // The middle of the cubic Bezier, and its tangent there.
        var middle = new LatLon(
            (start.Lat + (3.0 * fillet.P1Lat) + (3.0 * fillet.P2Lat) + end.Lat) / 8.0,
            (start.Lon + (3.0 * fillet.P1Lon) + (3.0 * fillet.P2Lon) + end.Lon) / 8.0
        );
        var tail = new LatLon((start.Lat + fillet.P1Lat) / 2.0, (start.Lon + fillet.P1Lon) / 2.0);
        var nose = new LatLon((end.Lat + fillet.P2Lat) / 2.0, (end.Lon + fillet.P2Lon) / 2.0);
        double tangent = GeoMath.BearingTo(tail, nose);
        var eastward = new TrueHeading((tangent < 180.0) ? tangent : (tangent - 180.0));
        AircraftState arrival = Holding(stage, Asker, middle, GeoMath.ProjectPoint(middle, eastward, 0.01));
        return (arrival, fillet.OtherNode(from));
    }

    /// <summary>
    /// A B738 just clear of a north-field runway on <paramref name="exit"/>: past its northern bar, halfway along the first stretch of the
    /// exit long enough to stand between two nodes, facing on.
    /// </summary>
    private static AircraftState ClearOfTheNorthRunway(Stage stage, string runway, string exit)
    {
        GroundNode at = GroundNodeOf(
            stage
                .Layout.GetRunwayHoldShortNodes(runway)
                .Where(node => node.Edges.Any(edge => edge.MatchesTaxiway(exit)))
                .MaxBy(node => node.Position.Lat),
            $"runway {runway} bar on {exit}"
        );
        GroundNode next = NorthOf(at, at, exit);
        while (GeoMath.DistanceNm(at.Position, next.Position) * GeoMath.FeetPerNm < RoomBetweenNodesFt)
        {
            (at, next) = (next, NorthOf(next, at, exit));
        }

        var between = new LatLon((at.Position.Lat + next.Position.Lat) / 2.0, (at.Position.Lon + next.Position.Lon) / 2.0);
        return Holding(stage, Asker, between, next.Position);
    }

    private static GroundNode NorthOf(GroundNode node, GroundNode from, string taxiway) =>
        GroundNodeOf(
            node.Edges.OfType<GroundEdge>()
                .Where(edge => edge.MatchesTaxiway(taxiway))
                .Select(edge => edge.OtherNode(node))
                .Where(other => other.Id != from.Id)
                .MaxBy(other => other.Position.Lat),
            $"{taxiway} beyond node {node.Id}"
        );

    private Stage NewStage() => NewStage(null);

    /// <summary>OAK with <paramref name="runwayInUse"/> set for the session; null leaves it to the facility, which uses 30.</summary>
    private Stage NewStage(string? runwayInUse)
    {
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        SimulationEngine engine = AiTestFixture.LoadWith(
            AiTestFixture.ParkedAtOak,
            _zoa!,
            7,
            [ground],
            runwayInUse,
            position => new ObserverBrain(position)
        );
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        // The first second fills the roster of positions that answer pilots; without it a standby never reaches the request.
        AiTestFixture.Tick(engine, 1);
        return new Stage(engine, OakLayout(), ground);
    }

    private static LatLon Crossing(Stage stage, string a, string b) =>
        GroundNodeOf(stage.Layout.FindIntersectionNode(a, b), $"{a}/{b} intersection").Position;

    private static AircraftState Holding(Stage stage, string callsign, LatLon at, LatLon toward) =>
        HoldingOnTheTaxiway(stage.Engine, stage.Layout, callsign, at, toward);

    private static (RouteInMind Found, WordedRoute Worded) Ask(RouteService service, TaxiGoal goal)
    {
        RouteInMind? found = service.Find(new RouteQuery(Asker, goal, new HashSet<(int From, int To)>(), null));
        Assert.NotNull(found);
        WordedRoute? worded = service.Word(found);
        Assert.NotNull(worded);
        return (found, worded);
    }

    private static IEnumerable<(int From, int To)> NodesOf(TaxiRoute route) =>
        route.Segments.Select(segment => (segment.FromNodeId, segment.ToNodeId));

    /// <summary>OAK Ground over a real engine.</summary>
    private sealed record Stage(SimulationEngine Engine, AirportGroundLayout Layout, AiPositionConfig Ground)
    {
        public AiRuleScope ScopeOf(AircraftState aircraft) => new RuleProbe(Engine, Ground).Scope([aircraft], Engine.Scenario!.ElapsedSeconds);
    }
}
