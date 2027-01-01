using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// San Francisco arrivals on 28L bound for the north side: they leave the runway to the right at D and hold between the runways, and one
/// that came off to the left all the same goes round the west end by B, Z and C, crossing no runway.
/// </summary>
public class SfoNorthSideArrivalTests
{
    private const string Callsign = "UAL4607";

    /// <summary>How far right of both 28s a stand lies to be on the north side, in feet.</summary>
    private const double NorthSideFt = 250.0;

    private static readonly string[] The28s = ["28L", "28R"];

    private static readonly HashSet<(int From, int To)> NoMoves = [];

    /// <summary>The first choice as it is for an airport that lists no runway side.</summary>
    private static readonly ArrivalSides NoLists = new([], []);

    private readonly ITestOutputHelper _output;

    public SfoNorthSideArrivalTests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _output = output;
    }

    [Theory]
    [InlineData("41-12")]
    [InlineData("42-3")]
    [InlineData("SIG5")]
    public void AnArrivalLeftOff28LAtE_GoesRoundTheWestEnd(string stand) => AssertGoesRoundTheWestEnd(LandedAtE(), stand);

    [Theory]
    [InlineData("41-12")]
    [InlineData("42-3")]
    [InlineData("SIG5")]
    public void AnArrivalLeftOff28LAtK_GoesRoundTheWestEnd(string stand) =>
        AssertGoesRoundTheWestEnd(LandedAndStopped(Callsign, "B738", "K", "EL K"), stand);

    private static void AssertGoesRoundTheWestEnd((SimulationEngine Engine, AircraftState Jet, AiPositionConfig Ground) landed, string stand)
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = landed;
        double nowSeconds = engine.Scenario!.ElapsedSeconds;
        TaxiInRequested(jet, stand, nowSeconds);
        TrueHeading nose = jet.TrueHeading;
        var run = new GroundBrainRun(engine, ground, [jet], 1);

        for (int second = 1; (second < 60) && (run.Moved.Count == 0); second++)
        {
            run.Tick(nowSeconds + second);
        }

        TaxiRoute? route = jet.Ground.AssignedTaxiRoute;
        Assert.True(route is not null, run.Issued);
        double offNoseDeg = nose.AbsAngleTo(new TrueHeading(route.Segments[0].Edge.DepartureBearing));
        Assert.True(offNoseDeg <= 100.0, $"{run.Issued}: sets out {offNoseDeg:F0} degrees off the nose");
        Assert.Equal(["B", "Z", "C"], TaxiRouteFormatter.CleanTaxiwaySequence(route).Take(3));
        Assert.Empty(HoldShortsOn(engine.World.GetSnapshot().Single(a => a.Callsign == jet.Callsign).Ground.Layout!, route));
    }

    [Theory]
    [InlineData("EJA791", "CL30")]
    [InlineData("N377L", "PC12")]
    [InlineData("FDX303", "B752")]
    public void GeneralAviationAndCargoWithNoRemark_Leave28LRightAtD(string callsign, string type) => AssertLeavesRightAtD(callsign, type, "");

    /// <summary>T branches off 28L before D, and a jet that fits between the runways at D still passes it.</summary>
    [Theory]
    [InlineData("UAL101", "B738", "/V/ PARKING 41-12")]
    [InlineData("UAL102", "A321", "/V/ PARKING SIG5")]
    public void ANorthSideRemark_Leaves28LRightAtD(string callsign, string type, string remark) => AssertLeavesRightAtD(callsign, type, remark);

    /// <summary>
    /// From E off 28L every way to a north-side stand sets out ahead of the nose and drives onto no runway's hold-short bar; no way to
    /// another stand moves. "Before" is the first choice without the facility's lists.
    /// </summary>
    [Fact]
    public void OffE_EveryNorthSideStandIsReachedAhead_AndNoOtherRouteMoves()
    {
        (AiRuleScope scope, AircraftState jet) = AskingOffE();
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        List<string> wrong = [];
        int north = 0;
        int turned = 0;
        int other = 0;
        foreach (GroundNode stand in layout.Nodes.Values.Where(node => (node.Type == GroundNodeType.Parking) && (node.Name is not null)))
        {
            var to = TaxiDestination.ToParking(stand.Name!);
            if (TaxiFlow.FirstChoice(scope, jet, layout, TaxiInstruction.PreviewAuto(scope, jet, layout, to)) is not { } now)
            {
                continue;
            }

            TaxiRoute was = TaxiFlow.FirstChoice(scope, jet, layout, TaxiInstruction.PreviewAuto(scope, jet, layout, to), NoLists)!;
            string told = Moved(stand.Name!, was, now);
            if (!IsOnTheNorthSide(stand))
            {
                other++;
                AddUnless(wrong, NodesOf(was).SequenceEqual(NodesOf(now)), told);
                continue;
            }

            bool turnedAbout = OffNoseDeg(jet, layout, was) > 100.0;
            north++;
            turned += turnedAbout ? 1 : 0;
            AddUnless(wrong, OffNoseDeg(jet, layout, now) <= 100.0, told);
            AddUnless(wrong, !HoldShortsOn(layout, now).Any(), told);
        }

        _output.WriteLine($"{north} north-side stands, {turned} of them behind the nose before; {other} other stands");
        Assert.NotEqual(0, turned);
        Assert.NotEqual(0, other);
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong of {north} north ({turned} turned) and {other} other:\n{string.Join('\n', wrong)}");
    }

    /// <summary>
    /// Off 28L to the left at L, east of the 01s, every stand on the runway's own side is reached as without the list, whose way there
    /// crosses the 01s, and every way to a north-side stand holds short of neither 28.
    /// </summary>
    [Fact]
    public void OffLToTheLeft_OnlyTheNorthSideIsTakenRoundTheWestEnd()
    {
        (AiRuleScope scope, AircraftState jet) = AskingOffL();
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        ArrivalSides withoutTheList = ArrivalSides.Of(FacilityOpsDatabase.For("SFO")) with { CrossesNoRunwayOff = [] };
        List<string> wrong = [];
        int north = 0;
        int south = 0;
        foreach (GroundNode stand in layout.Nodes.Values.Where(node => (node.Type == GroundNodeType.Parking) && (node.Name is not null)))
        {
            var to = TaxiDestination.ToParking(stand.Name!);
            if (TaxiInstruction.PreviewAuto(scope, jet, layout, to) is not { } routers)
            {
                continue;
            }

            TaxiRoute was = TaxiFlow.FirstChoice(scope, jet, layout, routers, withoutTheList)!;
            TaxiRoute now = TaxiFlow.FirstChoice(scope, jet, layout, routers)!;
            if (IsLeftOf28L(stand))
            {
                south++;
                AddUnless(wrong, NodesOf(was).SequenceEqual(NodesOf(now)), Moved(stand.Name!, was, now));
            }
            else if (IsOnTheNorthSide(stand))
            {
                north++;
                AddUnless(wrong, !HoldsShortOfThe28s(layout, now), Moved(stand.Name!, was, now));
                _output.WriteLine($"{Moved(stand.Name!, was, now)}; bars met: {BarsMet(layout, now)}");
            }
        }

        _output.WriteLine($"{north} north-side stands and {south} stands south of 28L");
        Assert.NotEqual(0, north);
        Assert.NotEqual(0, south);
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong of {north} north and {south} south:\n{string.Join('\n', wrong)}");
    }

    /// <summary>
    /// The jet of <see cref="LandedAtE"/> put where one stands that left 28L to the left at L: one node past L's bar, nose away from the
    /// runway. Put there by hand, since a B738 told EL L or EL N rolls on to E.
    /// </summary>
    private static (AiRuleScope Scope, AircraftState Jet) AskingOffL()
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAtE();
        AiRuleScope scope = new RuleProbe(engine, ground).Scope([jet], engine.Scenario!.ElapsedSeconds);
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        GroundNode bar = Assert.Single(
            layout.Nodes.Values,
            node =>
                (node.Type == GroundNodeType.RunwayHoldShort)
                && (node.RunwayId?.Contains("28L") == true)
                && node.Edges.Any(edge => edge.MatchesTaxiway("L"))
                && IsLeftOf28L(node)
        );
        GroundNode clear = bar.Edges.Where(edge => edge.MatchesTaxiway("L")).Select(edge => edge.OtherNode(bar)).MinBy(node => FeetRightOf28L(node))!;
        jet.Position = clear.Position;
        jet.TrueHeading = new TrueHeading(GeoMath.BearingTo(bar.Position, clear.Position));
        jet.Ground.CurrentTaxiway = "L";
        jet.Phases = new PhaseList();
        jet.Phases.Add(new HoldingAfterExitPhase("28L", "L", null, null));
        jet.Phases.Start(CommandDispatcher.BuildMinimalContext(jet, ActiveRunways.Empty, layout));
        return (scope, jet);
    }

    private static bool HoldsShortOfThe28s(AirportGroundLayout layout, TaxiRoute route) =>
        HoldShortsOn(layout, route).Any(id => The28s.Any(end => layout.Nodes[id].RunwayId?.Contains(end) == true));

    private static string BarsMet(AirportGroundLayout layout, TaxiRoute route) =>
        string.Join(' ', HoldShortsOn(layout, route).Select(id => layout.Nodes[id].RunwayId?.ToString()).Distinct());

    private static bool IsLeftOf28L(GroundNode node) => FeetRightOf28L(node) < 0.0;

    private static double FeetRightOf28L(GroundNode node)
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("SFO", "28L")!;
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        return GeoMath.SignedCrossTrackDistanceNm(node.Position, threshold, runway.TrueHeading) * GeoMath.FeetPerNm;
    }

    /// <summary>
    /// A freighter off 28L to the right at D stands between the runways, and the router's way south turns it about, straight back over 28L:
    /// it is not held ahead, and gets the route it gets without the facility's list.
    /// </summary>
    [Theory]
    [InlineData("F21")]
    [InlineData("6-1")]
    public void OffDToTheRight_AStandSouthOf28LIsReachedAsWithoutTheList(string stand)
    {
        (AiRuleScope scope, AircraftState jet) = AskingOffD();
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, jet, layout, TaxiDestination.ToParking(stand))!;
        Assert.True(SearchStart.TurnsAbout(jet, layout, routers), $"{Words(routers)} does not turn it about");
        TaxiRoute withoutTheList = TaxiFlow.FirstChoice(scope, jet, layout, routers, NoLists)!;

        TaxiRoute first = TaxiFlow.FirstChoice(scope, jet, layout, routers)!;

        Assert.True(NodesOf(withoutTheList).SequenceEqual(NodesOf(first)), Moved(stand, withoutTheList, first));
    }

    /// <summary>From D right of 28L every stand is reached the way it is without the facility's lists.</summary>
    [Fact]
    public void OffDToTheRight_NoRouteMoves()
    {
        (AiRuleScope scope, AircraftState jet) = AskingOffD();
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        List<string> wrong = [];
        int north = 0;
        int other = 0;
        foreach (GroundNode stand in layout.Nodes.Values.Where(node => (node.Type == GroundNodeType.Parking) && (node.Name is not null)))
        {
            var to = TaxiDestination.ToParking(stand.Name!);
            if (TaxiInstruction.PreviewAuto(scope, jet, layout, to) is not { } routers)
            {
                continue;
            }

            TaxiRoute was = TaxiFlow.FirstChoice(scope, jet, layout, routers, NoLists)!;
            TaxiRoute now = TaxiFlow.FirstChoice(scope, jet, layout, routers)!;
            north += IsOnTheNorthSide(stand) ? 1 : 0;
            other += IsOnTheNorthSide(stand) ? 0 : 1;
            AddUnless(wrong, NodesOf(was).SequenceEqual(NodesOf(now)), Moved(stand.Name!, was, now));
        }

        string counts = $"{north} north-side stands and {other} other stands";
        _output.WriteLine(counts);
        Assert.NotEqual(0, north);
        Assert.NotEqual(0, other);
        Assert.True(wrong.Count == 0, $"{wrong.Count} moved of {counts}:\n{string.Join('\n', wrong)}");
    }

    /// <summary>
    /// A reroute keeps to the rule of the route it replaces: with a leg of Z forbidden the only way by the taxiways left crosses both 28s,
    /// so there is none.
    /// </summary>
    [Theory]
    [InlineData("E")]
    [InlineData("K")]
    public void ARerouteRoundABlockedZ_CrossesNoRunway(string exit)
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) =
            (exit == "E") ? LandedAtE() : LandedAndStopped(Callsign, "B738", exit, $"EL {exit}");
        AiRuleScope scope = new RuleProbe(engine, ground).Scope([jet], engine.Scenario!.ElapsedSeconds);
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        var routes = new RouteService(scope);
        var goal = new TaxiGoal(null, "41-12");
        RouteInMind first = Assert.IsType<RouteInMind>(routes.Find(new RouteQuery(jet.Callsign, goal, NoMoves, null)));
        TaxiRouteSegment onZ = MiddleLegOf(routes.RouteOf(first.Ticket), "Z");

        RouteInMind? reroute = routes.Find(new RouteQuery(jet.Callsign, goal, BothWaysOf(onZ), first.Ticket));

        if (reroute is not null)
        {
            TaxiRoute found = routes.RouteOf(reroute.Ticket);
            Assert.False(HoldShortsOn(layout, found).Any(), $"{Words(found)} meets the bars of {BarsMet(layout, found)}");
        }
    }

    /// <summary>
    /// To north-side stands all over the field, with legs of the first route forbidden in turn, no held reroute is worded into a route that
    /// drives onto a runway's bar. No wording on this map puts a bar into a held route, so this stays green without the check on the words
    /// in <c>RouteService.Word</c>: it is there for a map or a wording that would.
    /// </summary>
    [Theory]
    [InlineData("E")]
    [InlineData("K")]
    public void EveryHeldReroute_IsWordedOffTheRunways(string exit)
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) =
            (exit == "E") ? LandedAtE() : LandedAndStopped(Callsign, "B738", exit, $"EL {exit}");
        AiRuleScope scope = new RuleProbe(engine, ground).Scope([jet], engine.Scenario!.ElapsedSeconds);
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        var routes = new RouteService(scope);
        List<string> wrong = [];
        HashSet<string> judged = [];
        int held = 0;
        int worded = 0;
        // Every sixteenth stand and every third leg: wording each reroute of them all takes many minutes.
        IEnumerable<GroundNode> northStands = layout
            .Nodes.Values.Where(node => (node.Type == GroundNodeType.Parking) && (node.Name is not null) && IsOnTheNorthSide(node))
            .OrderBy(node => node.Name, StringComparer.Ordinal)
            .Where((_, index) => index % 16 == 0);
        foreach (GroundNode stand in northStands)
        {
            var goal = new TaxiGoal(null, stand.Name!);
            if (
                (routes.Find(new RouteQuery(jet.Callsign, goal, NoMoves, null)) is not { } found)
                || (routes.Word(found) is not { } first)
                || !TaxiFlow.KeepsOffTheRunways(scope, jet, layout, routes.RouteOf(first.Ticket))
            )
            {
                continue;
            }

            foreach (TaxiRouteSegment leg in routes.RouteOf(first.Ticket).Segments.Where((_, index) => index % 3 == 0))
            {
                if (routes.Find(new RouteQuery(jet.Callsign, goal, BothWaysOf(leg), first.Ticket)) is not { } reroute)
                {
                    continue;
                }

                // The same route to the same stand is worded the same, so each is judged once.
                if (!judged.Add($"{stand.Name} {string.Join(' ', NodesOf(routes.RouteOf(reroute.Ticket)))}"))
                {
                    continue;
                }

                held++;
                if (routes.Word(reroute) is not { } said)
                {
                    continue;
                }

                worded++;
                TaxiRoute driven = routes.RouteOf(said.Ticket);
                AddUnless(wrong, !HoldShortsOn(layout, driven).Any(), $"{stand.Name} without {leg.FromNodeId}-{leg.ToNodeId}: {Words(driven)}");
            }
        }

        _output.WriteLine($"off {exit}: {held} held reroutes found, {worded} of them worded");
        Assert.NotEqual(0, held);
        Assert.NotEqual(0, worded);
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong of {worded}:\n{string.Join('\n', wrong)}");
    }

    /// <summary>
    /// With an aircraft stopped on Z the jet waits for it, and is taxied round the west end once it has gone. The reroute by E would turn
    /// the jet about, which already keeps it from being issued here.
    /// </summary>
    [Fact]
    public void OffE_WithAnAircraftStoppedOnZ_WaitsThenGoesRoundTheWestEnd()
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAtE();
        double nowSeconds = engine.Scenario!.ElapsedSeconds;
        AiRuleScope scope = new RuleProbe(engine, ground).Scope([jet], nowSeconds);
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        TaxiRouteSegment onZ = MiddleLegOf(FirstChoiceOf(scope, jet, TaxiDestination.ToParking("41-12")), "Z");
        AircraftState blocker = StoppedOn(engine, layout, onZ);
        TaxiInRequested(jet, "41-12", nowSeconds);
        var run = new GroundBrainRun(engine, ground, [jet, blocker], 1);

        for (int second = 1; second <= 60; second++)
        {
            run.Tick(nowSeconds + second);
        }

        _output.WriteLine(run.Issued);
        Assert.True(jet.Ground.AssignedTaxiRoute is null, run.Issued);
        Assert.Contains(
            run.Timeline,
            said => IsStandby(said.Command.Canonical) && said.Command.Intent.Rationale.Contains($"{blocker.Callsign} stopped on the route")
        );

        run.World.Remove(blocker);
        engine.World.RemoveAircraft(blocker.Callsign);
        for (int second = 61; (second <= 180) && (run.Moved.Count == 0); second++)
        {
            run.Tick(nowSeconds + second);
        }

        TaxiRoute? route = jet.Ground.AssignedTaxiRoute;
        Assert.True(route is not null, run.Issued);
        Assert.Equal(["B", "Z", "C"], TaxiRouteFormatter.CleanTaxiwaySequence(route).Take(3));
        Assert.Empty(HoldShortsOn(layout, route));
    }

    /// <summary>
    /// The aircraft stopped on Z gives way to the jet, so standing by would never end. There is no reroute that crosses no runway, so the
    /// jet is sent the first route: the other stands idle.
    /// </summary>
    [Fact]
    public void OffE_InACircleOfWaitsWithAnAircraftOnZ_CrossesNoRunway()
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAtE();
        double nowSeconds = engine.Scenario!.ElapsedSeconds;
        AiRuleScope scope = new RuleProbe(engine, ground).Scope([jet], nowSeconds);
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        TaxiRouteSegment onZ = MiddleLegOf(FirstChoiceOf(scope, jet, TaxiDestination.ToParking("41-12")), "Z");
        AircraftState blocker = StoppedOn(engine, layout, onZ);
        // What GIVEWAY sets; the command itself wants a taxi route, and this aircraft has none.
        blocker.Ground.Hold = HoldDirective.GiveWay(jet.Callsign);
        TaxiInRequested(jet, "41-12", nowSeconds);
        var run = new GroundBrainRun(engine, ground, [jet, blocker], 1);

        for (int second = 1; (second <= 60) && !run.Moved.Contains(jet.Callsign); second++)
        {
            run.Tick(nowSeconds + second);
        }

        _output.WriteLine(run.Issued);
        TaxiRoute? route = jet.Ground.AssignedTaxiRoute;
        Assert.True(route is not null, run.Issued);
        Assert.False(HoldShortsOn(layout, route).Any(), $"{run.Issued}: meets the bars of {BarsMet(layout, route)}");
        Assert.Equal(["B", "Z", "C"], TaxiRouteFormatter.CleanTaxiwaySequence(route).Take(3));
    }

    /// <summary>Right of 28L no rule holds the reroute: it is the cheapest way clear of the forbidden leg, runway bars and all.</summary>
    [Fact]
    public void OffDToTheRight_ARerouteIsHeldToNoRule()
    {
        (AiRuleScope scope, AircraftState jet) = AskingOffD();
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        var routes = new RouteService(scope);
        var goal = new TaxiGoal(null, "F21");
        RouteInMind first = Assert.IsType<RouteInMind>(routes.Find(new RouteQuery(jet.Callsign, goal, NoMoves, null)));
        TaxiRoute usual = routes.RouteOf(first.Ticket);
        HashSet<(int From, int To)> forbidden = BothWaysOf(usual.Segments[usual.Segments.Count / 2]);
        TaxiRoute unheld = Assert.IsType<TaxiRoute>(SearchedBetweenTheEndsOf(jet, layout, usual, forbidden));
        Assert.NotEmpty(HoldShortsOn(layout, unheld));

        RouteInMind reroute = Assert.IsType<RouteInMind>(routes.Find(new RouteQuery(jet.Callsign, goal, forbidden, first.Ticket)));

        TaxiRoute found = routes.RouteOf(reroute.Ticket);
        Assert.True(NodesOf(unheld).SequenceEqual(NodesOf(found)), Moved("F21", unheld, found));
    }

    private static TaxiRoute? SearchedBetweenTheEndsOf(
        AircraftState aircraft,
        AirportGroundLayout layout,
        TaxiRoute route,
        HashSet<(int From, int To)> forbidden
    )
    {
        AircraftCategory category = AircraftCategorization.Categorize(aircraft.AircraftType);
        WakeTurbulenceData.WakeClass wake = WakeTurbulenceData.WakeClassForType(aircraft.AircraftType, category);
        var goal = new HashSet<int> { route.Segments[^1].ToNodeId };
        var request = new NearestGoalRequest(goal, null, null, forbidden, NearestGoalRequest.NoCostedStretches);
        int from = route.Segments[0].FromNodeId;
        return layout.Nodes.ContainsKey(from)
            ? TaxiPathfinder.FindRouteToNearestGoal(layout, from, category, wake, request)?.Route
            : SearchStart.From(aircraft, layout, route, SearchStart.FirstOnTheMap(layout, route)!).Search(aircraft, layout, request);
    }

    private static TaxiRouteSegment MiddleLegOf(TaxiRoute route, string taxiway)
    {
        List<TaxiRouteSegment> along = [.. route.Segments.Where(segment => segment.TaxiwayName == taxiway)];
        Assert.True(along.Count > 0, $"{Words(route)} has no leg on {taxiway}");
        return along[along.Count / 2];
    }

    private static HashSet<(int From, int To)> BothWaysOf(TaxiRouteSegment leg) => [(leg.FromNodeId, leg.ToNodeId), (leg.ToNodeId, leg.FromNodeId)];

    /// <summary>
    /// A B738 with nothing to do, holding in position half way along <paramref name="leg"/> and facing back along it: one facing the leg's
    /// own way would be a queue, not traffic in the way.
    /// </summary>
    private static AircraftState StoppedOn(SimulationEngine engine, AirportGroundLayout layout, TaxiRouteSegment leg)
    {
        LatLon from = layout.Nodes[leg.FromNodeId].Position;
        LatLon to = layout.Nodes[leg.ToNodeId].Position;
        var aircraft = new AircraftState
        {
            Callsign = "SWA100",
            AircraftType = "B738",
            Position = new LatLon((from.Lat + to.Lat) / 2.0, (from.Lon + to.Lon) / 2.0),
            TrueHeading = new TrueHeading(GeoMath.BearingTo(to, from)),
            IsOnGround = true,
            AirportId = "SFO",
            Phases = new PhaseList(),
        };
        aircraft.Ground.Layout = layout;
        aircraft.Ground.CurrentTaxiway = leg.TaxiwayName;
        aircraft.Phases.Add(new HoldingInPositionPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        engine.World.AddAircraft(aircraft);
        return aircraft;
    }

    /// <summary>The jet of <see cref="LandedAtE"/> with a rule evaluation to ask San Francisco's ground position for its route.</summary>
    internal static (AiRuleScope Scope, AircraftState Jet) AskingOffE()
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAtE();
        return (new RuleProbe(engine, ground).Scope([jet], engine.Scenario!.ElapsedSeconds), jet);
    }

    /// <summary>A B752 freighter with no stand in its remarks, landed on 28L and stopped off it on D: right, between the runways.</summary>
    private static (AiRuleScope Scope, AircraftState Jet) AskingOffD()
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAndStopped("FDX303", "B752", "D", null);
        return (new RuleProbe(engine, ground).Scope([jet], engine.Scenario!.ElapsedSeconds), jet);
    }

    /// <summary>The nodes <paramref name="route"/> drives onto that are a runway's hold-short bar.</summary>
    private static IEnumerable<int> HoldShortsOn(AirportGroundLayout layout, TaxiRoute route) =>
        NodesOf(route).Where(id => layout.Nodes.TryGetValue(id, out GroundNode? node) && (node.Type == GroundNodeType.RunwayHoldShort));

    private static string Moved(string stand, TaxiRoute was, TaxiRoute now) =>
        $"{stand}: {Words(was)} ({was.TotalDistanceFt:F0} ft) became {Words(now)} ({now.TotalDistanceFt:F0} ft)";

    private static bool IsOnTheNorthSide(GroundNode stand) =>
        The28s.All(end =>
        {
            RunwayInfo runway = NavigationDatabase.Instance.GetRunway("SFO", end)!;
            var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
            return GeoMath.SignedCrossTrackDistanceNm(stand.Position, threshold, runway.TrueHeading) * GeoMath.FeetPerNm > NorthSideFt;
        });

    private static double OffNoseDeg(AircraftState jet, AirportGroundLayout layout, TaxiRoute route) =>
        jet.TrueHeading.AbsAngleTo(new TrueHeading(SearchStart.FirstOnTheMap(layout, route)!.Edge.DepartureBearing));

    private static IEnumerable<int> NodesOf(TaxiRoute route) => route.Segments.Select(segment => segment.ToNodeId);

    private static string Words(TaxiRoute route) => string.Join(' ', TaxiRouteFormatter.CleanTaxiwaySequence(route));

    private static void AddUnless(List<string> wrong, bool right, string told)
    {
        if (!right)
        {
            wrong.Add(told);
        }
    }

    private static void AssertLeavesRightAtD(string callsign, string type, string remark)
    {
        ShortFinalArrival.Spawned spawned = ShortFinalArrival.SpawnClearedToLand("SFO", "28L", type, callsign, 3)!;
        spawned.Aircraft.FlightPlan.ReplaceRemarks(remark);
        AircraftState arrival = AiTestFixture.TickUntil(spawned.Engine, callsign, IsStoppedOffTheRunway, 420);
        LatLon threshold = LandingThreshold.Resolve(spawned.Runway, arrival.Ground.Layout);
        double rightFt = GeoMath.SignedCrossTrackDistanceNm(arrival.Position, threshold, spawned.Runway.TrueHeading) * GeoMath.FeetPerNm;
        Assert.Equal(("D", true), (arrival.Ground.CurrentTaxiway, rightFt > 0.0));
    }

    /// <summary>A B738 for the gates, landed on 28L and stopped off it on E: left, as an airline jet with no stand in its remarks leaves.</summary>
    internal static (SimulationEngine Engine, AircraftState Jet, AiPositionConfig Ground) LandedAtE() =>
        LandedAndStopped(Callsign, "B738", "E", null);

    private static (SimulationEngine Engine, AircraftState Jet, AiPositionConfig Ground) LandedAndStopped(
        string callsign,
        string type,
        string exit,
        string? instruction
    )
    {
        SimulationEngine engine = ShortFinalArrival.SpawnClearedToLand("SFO", "28L", type, callsign, 4)!.Engine;
        if (instruction is not null)
        {
            CommandResult told = engine.SendCommand(callsign, instruction);
            Assert.True(told.Success, told.Message);
        }

        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa()!;
        engine.Scenario!.ArtccConfig = zoa;
        AircraftState jet = AiTestFixture.TickUntil(engine, callsign, IsStoppedOffTheRunway, 420);
        Assert.Equal(exit, jet.Ground.CurrentTaxiway);
        return (engine, jet, TestAiPositions.SfoGround(zoa));
    }

    private static bool IsStoppedOffTheRunway(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase) && (aircraft.GroundSpeed < 0.5);
}
