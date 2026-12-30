using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// OAK's one-way taxi flow for runway 30: its stretches on the real layout, what a route pays for them, and the first choice a held
/// push judges a taxi by.
/// </summary>
public class TaxiFlowTests
{
    private const string Asker = "SWA200";
    private const string Pusher = "SWA300";

    private static readonly string[] SfoRunwayEnds = ["1L", "1R", "10L", "10R", "19L", "19R", "28L", "28R"];

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public TaxiFlowTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Theory]
    [InlineData("U")]
    [InlineData("B")]
    public void Stretch_ResolvesToMovesOnItsTaxiway_FromWToT(string taxiway)
    {
        AirportGroundLayout layout = OakLayout();
        IReadOnlySet<(int From, int To)> moves = StretchOn(layout, taxiway).Moves;

        Assert.All(
            moves,
            move =>
                Assert.True(
                    layout.Nodes[move.From].Edges.Any(edge => (edge is GroundEdge) && (edge.TaxiwayName == taxiway) && edge.HasNode(move.To)),
                    $"{move} is no straight edge of {taxiway}"
                )
        );
        List<int> along = Along(layout, moves, taxiway);
        Assert.Equal(moves.Count + 1, along.Count);
        Assert.Equal(layout.FindIntersectionNode(taxiway, "T")!.Id, along[^1]);
    }

    [Fact]
    public void Stretch_IsPaidOncePerEntry()
    {
        AirportGroundLayout layout = OakLayout();
        CostedStretch stretch = StretchOn(layout, "U");
        List<int> along = Along(layout, stretch.Moves, "U");

        Assert.Equal(1.0, PaidOn(layout, stretch, along[..4]), 9);
        Assert.Equal(1.0, PaidOn(layout, stretch, along[1..4]), 9);
        Assert.Equal(2.0, PaidOn(layout, stretch, [along[0], along[1], along[0], along[1]]), 9);
        Assert.Equal(0.0, PaidOn(layout, stretch, [.. along.AsEnumerable().Reverse()]), 9);
    }

    [Fact]
    public void RoutersOwnRouteOverU_EntersTheStretchOnce()
    {
        if (_zoa is null)
        {
            return;
        }

        (AiRuleScope scope, AircraftState arrival) = ArrivalAtW5();
        AirportGroundLayout layout = scope.Tick.LayoutFor(arrival)!;
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, arrival, layout, TaxiDestination.ToParking("29"))!;
        Assert.Equal(["W", "U", "TE"], TaxiRouteFormatter.CleanTaxiwaySequence(routers));
        List<int> nodes = [routers.Segments[0].FromNodeId, .. routers.Segments.Select(segment => segment.ToNodeId)];

        Assert.Equal(1.0, PaidOn(layout, StretchOn(layout, "U"), nodes), 9);
    }

    [Fact]
    public void StretchNotOnTheLayout_ResolvesToNothing_IsWarnedAboutOnce_AndBindsNobody()
    {
        if (_zoa is null)
        {
            return;
        }

        // No other test may have resolved this layout's stretches.
        AirportGroundLayout layout = TestAirportGroundData.LoadUncached("OAK")!;
        (AiRuleScope scope, AircraftState arrival) = ArrivalAtW5();
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, arrival, layout, TaxiDestination.ToParking("29"))!;
        var unknown = new AgainstFlowStretch
        {
            Runway = "30",
            Taxiway = "U",
            From = "W",
            To = "ZZ",
            CostNm = 1.0,
            Source = "test",
        };
        using var log = WarningLogCapture.Install();

        Assert.Empty(TaxiFlow.StretchesOf(layout, [unknown]));
        Assert.Empty(TaxiFlow.StretchesOf(layout, [unknown]));

        Assert.Single(log.Warnings, warning => warning.Contains("U from W to ZZ", StringComparison.Ordinal));
        Assert.Contains("U", TaxiRouteFormatter.CleanTaxiwaySequence(routers));
        Assert.Same(routers, TaxiFlow.FirstChoice(scope, arrival, layout, routers));
    }

    [Theory]
    [InlineData(true, null, false)]
    [InlineData(false, "30", true)]
    public void ScopedStretch_BindsAnArrivalToAStand_OnlyWhenItsScopeCoversAStand(bool arrivalsOnly, string? toRunway, bool keepsRoutersRoute)
    {
        if (_zoa is null)
        {
            return;
        }

        // No other test may have resolved this layout's stretches.
        AirportGroundLayout layout = TestAirportGroundData.LoadUncached("OAK")!;
        (AiRuleScope scope, AircraftState arrival) = ArrivalAtW5();
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, arrival, layout, TaxiDestination.ToParking("29"))!;
        AgainstFlowStretch shipped = Assert.Single(FacilityOpsDatabase.For("OAK")!.AgainstTheFlow, stretch => stretch.Taxiway == "U");
        var scoped = new AgainstFlowStretch
        {
            Runway = shipped.Runway,
            Taxiway = shipped.Taxiway,
            From = shipped.From,
            To = shipped.To,
            CostNm = shipped.CostNm,
            ExceptFrom = shipped.ExceptFrom,
            ArrivalsOnly = arrivalsOnly,
            ToRunway = toRunway,
            Source = "test",
        };
        IReadOnlySet<(int From, int To)> againstTheFlow = Assert.Single(TaxiFlow.StretchesOf(layout, [scoped])).Costed.Moves;
        Assert.Contains(OnTheMap(routers), againstTheFlow.Contains);

        TaxiRoute first = TaxiFlow.FirstChoice(scope, arrival, layout, routers)!;

        if (keepsRoutersRoute)
        {
            Assert.Same(routers, first);
        }
        else
        {
            Assert.DoesNotContain(OnTheMap(first), againstTheFlow.Contains);
        }
    }

    /// <summary>A stretch of U toward W, which a departure from stand 29 to runway 30 drives on the router's route.</summary>
    [Theory]
    [InlineData(false, "30", true)]
    [InlineData(false, "28R", false)]
    [InlineData(true, null, false)]
    public void ScopedStretch_BindsADepartureToRunway30_OnlyWhenItsScopeCoversThatRunway(bool arrivalsOnly, string? toRunway, bool binds)
    {
        if (_zoa is null)
        {
            return;
        }

        // No other test may have resolved this layout's stretches.
        AirportGroundLayout layout = TestAirportGroundData.LoadUncached("OAK")!;
        (AiRuleScope scope, AircraftState departure) = ParkedAtStand29();
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, departure, layout, TaxiDestination.ToRunway("30"))!;
        var scoped = new AgainstFlowStretch
        {
            Runway = "30",
            Taxiway = "U",
            From = "T",
            To = "W",
            CostNm = 10.0,
            ArrivalsOnly = arrivalsOnly,
            ToRunway = toRunway,
            Source = "test",
        };
        IReadOnlySet<(int From, int To)> againstTheFlow = Assert.Single(TaxiFlow.StretchesOf(layout, [scoped])).Costed.Moves;
        Assert.Contains(OnTheMap(routers), againstTheFlow.Contains);

        TaxiRoute first = TaxiFlow.FirstChoice(scope, departure, layout, routers)!;

        if (binds)
        {
            Assert.DoesNotContain(OnTheMap(first), againstTheFlow.Contains);
        }
        else
        {
            Assert.Same(routers, first);
        }
    }

    /// <summary>A stretch of U for arrivals off runway 30 binds one that stands off it, and no other.</summary>
    [Theory]
    [InlineData("30", true)]
    [InlineData("28R", false)]
    [InlineData(null, false)]
    public void StretchOffARunway_BindsOnlyAnArrivalThatLeftThatRunway(string? runwayLeft, bool binds)
    {
        if (_zoa is null)
        {
            return;
        }

        // No other test may have resolved this layout's stretches.
        AirportGroundLayout layout = TestAirportGroundData.LoadUncached("OAK")!;
        (AiRuleScope scope, AircraftState arrival) = ArrivalAtW5();
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, arrival, layout, TaxiDestination.ToParking("29"))!;
        var offRunway30 = new AgainstFlowStretch
        {
            Runway = "30",
            Taxiway = "U",
            From = "W",
            To = "T",
            CostNm = 1.0,
            ArrivalsOnly = true,
            OffRunway = "30",
            Source = "test",
        };
        IReadOnlySet<(int From, int To)> againstTheFlow = Assert.Single(TaxiFlow.StretchesOf(layout, [offRunway30])).Costed.Moves;
        Assert.Contains(OnTheMap(routers), againstTheFlow.Contains);
        if (runwayLeft is not null)
        {
            HoldIn(arrival, layout, new HoldingAfterExitPhase(runwayLeft, "W5", null, null));
        }

        TaxiRoute first = TaxiFlow.FirstChoice(scope, arrival, layout, routers)!;

        if (binds)
        {
            Assert.DoesNotContain(OnTheMap(first), againstTheFlow.Contains);
        }
        else
        {
            Assert.Same(routers, first);
        }
    }

    /// <summary>
    /// SFO keeps an arrival off 28L ahead of its nose: the same jet in the same place, on a stand or off 28R, keeps the router's route
    /// though it turns the jet about.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SetOutAheadOff28L_LeavesAJetOnAStand_AndOneOff28R_AsTheyWere(bool onAStand)
    {
        (AiRuleScope scope, AircraftState jet) = SfoNorthSideArrivalTests.AskingOffE();
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, jet, layout, TaxiDestination.ToParking("42-3"))!;
        Assert.True(SearchStart.TurnsAbout(jet, layout, routers));
        Assert.False(SearchStart.TurnsAbout(jet, layout, TaxiFlow.FirstChoice(scope, jet, layout, routers)!));

        HoldIn(jet, layout, onAStand ? new AtParkingPhase() : new HoldingAfterExitPhase("28R", "E", null, null));

        Assert.Same(routers, TaxiFlow.FirstChoice(scope, jet, layout, routers));
    }

    [Fact]
    public void SetOutAheadOff28L_LeavesARouteToARunway_AsItWas()
    {
        (AiRuleScope scope, AircraftState jet) = SfoNorthSideArrivalTests.AskingOffE();
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        List<TaxiRoute> about =
        [
            .. SfoRunwayEnds
                .Select(runway => TaxiInstruction.PreviewAuto(scope, jet, layout, TaxiDestination.ToRunway(runway)))
                .OfType<TaxiRoute>()
                .Where(route => SearchStart.TurnsAbout(jet, layout, route)),
        ];

        Assert.NotEmpty(about);
        Assert.All(about, routers => AssertTheListChangesNothing(scope, jet, layout, routers));
    }

    [Theory]
    [InlineData("B17")]
    [InlineData("D16")]
    [InlineData("F7")]
    public void SetOutAheadOff28L_LeavesARouteThatSetsOutAhead_AsItWas(string stand)
    {
        (AiRuleScope scope, AircraftState jet) = SfoNorthSideArrivalTests.AskingOffE();
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, jet, layout, TaxiDestination.ToParking(stand))!;
        Assert.False(SearchStart.TurnsAbout(jet, layout, routers));

        AssertTheListChangesNothing(scope, jet, layout, routers);
    }

    [Theory]
    [InlineData("29")]
    [InlineData("8")]
    [InlineData("RON9")]
    [InlineData("1A")]
    [InlineData("D")]
    public void HeldPushAndFirstChoice_JudgeTheSameRoute(string stand)
    {
        if (_zoa is null)
        {
            return;
        }

        (AiRuleScope scope, AircraftState arrival) = ArrivalAtW5();
        AirportGroundLayout layout = scope.Tick.LayoutFor(arrival)!;
        TaxiRoute first = FirstChoiceOf(scope, arrival, TaxiDestination.ToParking(stand));

        TaxiRoute judged = ReservedTaxiHold.RouteToParking(scope, arrival, layout, stand)!;

        Assert.Equal(TaxiRouteFormatter.CleanTaxiwaySequence(first), TaxiRouteFormatter.CleanTaxiwaySequence(judged));
    }

    /// <summary>
    /// Past the bar, off any map node, the held push judges the route the first choice gives: from its own start node on, over the
    /// same nodes.
    /// </summary>
    [Theory]
    [InlineData("W5", "29")]
    [InlineData("W5", "8")]
    [InlineData("W5", "RON9")]
    [InlineData("W5", "1A")]
    [InlineData("W5", "A")]
    [InlineData("W5", "FDX4")]
    [InlineData("W4", "29")]
    [InlineData("W4", "8")]
    [InlineData("W4", "RON9")]
    [InlineData("W3", "29")]
    [InlineData("W3", "8")]
    [InlineData("W3", "RON9")]
    [InlineData("W3", "A")]
    [InlineData("W3", "FDX4")]
    public void HeldPushAndFirstChoice_JudgeTheSameRoute_PastTheBar(string exit, string stand)
    {
        if (_zoa is null)
        {
            return;
        }

        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, [ground]);
        AircraftState arrival = PastTheBarOf30(engine, OakLayout(), Asker, (exit, 60.0));
        AiRuleScope scope = new RuleProbe(engine, ground).Scope([arrival], engine.Scenario!.ElapsedSeconds);
        AirportGroundLayout layout = scope.Tick.LayoutFor(arrival)!;
        List<(int From, int To)> first = OnTheMap(FirstChoiceOf(scope, arrival, TaxiDestination.ToParking(stand)));

        List<(int From, int To)> judged = OnTheMap(ReservedTaxiHold.RouteToParking(scope, arrival, layout, stand)!);

        Assert.NotEmpty(first);
        Assert.Equal(first, judged.TakeLast(first.Count));
    }

    /// <summary>A held push reserves the alley an arrival off W5 is bound for: it is held on the way in the flow gives it.</summary>
    [Theory]
    [InlineData("TC", "10", "8")]
    [InlineData("TE", "30", "29")]
    public void HeldPushInTheAlley_JudgesTheArrivalOnWVT(string alley, string pushedOff, string stand)
    {
        if (_zoa is null)
        {
            return;
        }

        (AiRuleScope scope, AircraftState arrival) = ArrivalAtW5();
        TaxiInRequested(arrival, stand, scope.Now);
        AirportGroundLayout layout = scope.Tick.LayoutFor(arrival)!;
        scope.Reservations.Reserve(
            new GroundReservation
            {
                Holder = new AircraftState { Callsign = Pusher, AircraftType = "B738" },
                Stand = pushedOff,
                StandNode = GroundNodeOf(layout.FindParkingByName(pushedOff), $"stand {pushedOff}"),
                Layout = layout,
                Alley = layout.Nodes.Values.Where(node => node.Edges.All(edge => edge.MatchesTaxiway(alley))).Select(node => node.Id).ToHashSet(),
                WaitsOn = new HashSet<string>(StringComparer.Ordinal),
            }
        );
        TaxiRoute? judged = null;

        bool held = ReservedTaxiHold.Holds(
            scope,
            new TaxiAsk(arrival, scope.MemoFor(arrival), arrival.PendingPilotRequest!, "answer-taxi-in"),
            on => judged = ReservedTaxiHold.RouteToParking(scope, arrival, on, stand)
        );

        Assert.True(held);
        Assert.Equal(["W", "V", "T", alley], TaxiRouteFormatter.CleanTaxiwaySequence(judged!));
    }

    private (AiRuleScope Scope, AircraftState Arrival) ArrivalAtW5()
    {
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground]);
        AirportGroundLayout layout = OakLayout();
        LatLon at = GroundNodeOf(layout.FindIntersectionNode("W", "W5"), "W/W5 intersection").Position;
        LatLon toward = GroundNodeOf(layout.FindIntersectionNode("W", "B"), "W/B intersection").Position;
        AircraftState arrival = HoldingOnTheTaxiway(engine, layout, Asker, at, toward);
        return (new RuleProbe(engine, ground).Scope([arrival], engine.Scenario!.ElapsedSeconds), arrival);
    }

    private (AiRuleScope Scope, AircraftState Departure) ParkedAtStand29()
    {
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa!);
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground]);
        AirportGroundLayout layout = OakLayout();
        GroundNode stand = GroundNodeOf(layout.FindParkingByName("29"), "stand 29");
        LatLon nose = GeoMath.ProjectPoint(stand.Position, stand.TrueHeading!.Value, 0.05);
        AircraftState parked = HoldingOnTheTaxiway(engine, layout, Asker, stand.Position, nose);
        parked.Phases = new PhaseList();
        parked.Phases.Add(new AtParkingPhase());
        parked.Phases.Start(CommandDispatcher.BuildMinimalContext(parked, ActiveRunways.Empty, layout));
        parked.Ground.ParkingSpot = "29";
        return (new RuleProbe(engine, ground).Scope([parked], engine.Scenario!.ElapsedSeconds), parked);
    }

    /// <summary>
    /// At the end of a lead-in, nose in, the only way out lies behind: with no way ahead the first choice is the way with the flow, as it is
    /// without the facility's list, not the router's.
    /// </summary>
    [Fact]
    public void SetOutAheadOff28L_WithNoWayAhead_LeavesTheWayWithTheFlow()
    {
        (AiRuleScope scope, AircraftState jet) = SfoNorthSideArrivalTests.AskingOffE();
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        GroundNode end = GroundNodeOf(layout.FindParkingByName("F21"), "stand F21");
        IGroundEdge leadIn = Assert.Single(end.Edges);
        jet.Position = end.Position;
        jet.TrueHeading = new TrueHeading(GeoMath.BearingTo(leadIn.OtherNode(end).Position, end.Position));
        HoldIn(jet, layout, new HoldingAfterExitPhase("28L", "E", null, null));
        int moved = 0;
        foreach (GroundNode goal in layout.Nodes.Values.Where(node => (node.Type == GroundNodeType.Parking) && (node.Name is not null)))
        {
            if (TaxiInstruction.PreviewAuto(scope, jet, layout, TaxiDestination.ToParking(goal.Name!)) is not { Segments.Count: > 0 } routers)
            {
                continue;
            }

            Assert.True(SearchStart.TurnsAbout(jet, layout, routers), goal.Name);
            AssertTheListChangesNothing(scope, jet, layout, routers);
            moved += ReferenceEquals(routers, TaxiFlow.FirstChoice(scope, jet, layout, routers)) ? 0 : 1;
        }

        Assert.NotEqual(0, moved);
    }

    private static void HoldIn(AircraftState aircraft, AirportGroundLayout layout, Phase phase)
    {
        aircraft.Phases = new PhaseList();
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
    }

    private static void AssertTheListChangesNothing(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, TaxiRoute routers) =>
        Assert.Equal(
            OnTheMap(TaxiFlow.FirstChoice(scope, aircraft, layout, routers, [])!),
            OnTheMap(TaxiFlow.FirstChoice(scope, aircraft, layout, routers)!)
        );

    private static List<(int From, int To)> OnTheMap(TaxiRoute route) =>
        [.. route.Segments.Where(segment => segment.FromNodeId >= 0).Select(segment => (segment.FromNodeId, segment.ToNodeId))];

    /// <summary>The nodes of a stretch in the order it is driven, from its taxiway's junction with W.</summary>
    private static List<int> Along(AirportGroundLayout layout, IReadOnlySet<(int From, int To)> moves, string taxiway)
    {
        List<int> along = [layout.FindIntersectionNode(taxiway, "W")!.Id];
        while (moves.FirstOrDefault(move => move.From == along[^1]) is { To: not 0 } next)
        {
            along.Add(next.To);
        }

        return along;
    }

    private static CostedStretch StretchOn(AirportGroundLayout layout, string taxiway) =>
        Assert.Single(TaxiFlow.StretchesOf(layout), stretch => stretch.Known.Taxiway == taxiway).Costed;

    private static IGroundEdge EdgeOf(AirportGroundLayout layout, (int From, int To) move) =>
        layout.Nodes[move.From].Edges.First(edge => edge.HasNode(move.To));

    /// <summary>What the drive over <paramref name="nodes"/> costs more with the stretch costed than without, in nm.</summary>
    private static double PaidOn(AirportGroundLayout layout, CostedStretch stretch, List<int> nodes)
    {
        AircraftCategory category = AircraftCategorization.Categorize("B738");
        var free = SearchContext.Compile(
            layout,
            nodes[0],
            waypointSequence: [],
            destinationRunway: null,
            destinationParking: null,
            destinationSpot: null,
            destinationNodeId: nodes[^1],
            explicitHoldShorts: null,
            category: category,
            wakeClass: WakeTurbulenceData.WakeClassForType("B738", category),
            preference: RoutePreference.FewestTurns,
            diagnosticLog: null,
            waypointTurnHints: null,
            startHeadingTrue: null,
            startPose: null,
            aircraftLengthFt: null
        );
        return CostOf(free with { CostedStretches = [stretch] }, nodes) - CostOf(free, nodes);
    }

    private static double CostOf(SearchContext context, List<int> nodes)
    {
        var at = PartialRoute.StartAt(nodes[0]);
        foreach (int next in nodes.Skip(1))
        {
            IGroundEdge edge = EdgeOf(context.Layout, (at.HeadNodeId, next));
            GroundNode from = context.Layout.Nodes[at.HeadNodeId];
            GroundNode to = context.Layout.Nodes[next];
            at = at with
            {
                HeadNodeId = next,
                ArrivalBearing = GeometricAdmissibility.GetArrivalBearing(edge, from, to),
                LastEdge = edge,
                LastTaxiwayName = RouteCostFunction.ResolveTaxiwayName(edge, from.Id),
                Previous = at,
                Depth = at.Depth + 1,
                AccumulatedCost = at.AccumulatedCost + RouteCostFunction.IncrementalCost(at, edge, to, context),
                VisitedNodeIds = at.VisitedNodeIds.Add(next),
            };
        }

        return at.AccumulatedCost;
    }
}
