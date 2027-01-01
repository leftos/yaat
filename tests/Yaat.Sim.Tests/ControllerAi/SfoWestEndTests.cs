using System.Text.Json;
using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Services;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Gates;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.LiveTraffic;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;
using static Yaat.Sim.Tests.ControllerAi.SfoWestEndStage;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// San Francisco's west end, taxiway Z between C and Z2, which belongs to the tower while the 28s depart: where a taxi route holds short
/// of it, and the taxi that says so.
/// </summary>
public class SfoWestEndTests
{
    private static readonly HashSet<(int From, int To)> NoMoves = [];

    private readonly ITestOutputHelper _output;

    public SfoWestEndTests(ITestOutputHelper output)
    {
        TestVnasData.EnsureInitialized();
        _output = output;
    }

    /// <summary>
    /// Along Z the hold is short of the taxiway that bounds the stretch, turning onto Z it is short of Z, at the first node of the junction
    /// either way.
    /// </summary>
    [Theory]
    [InlineData("F21", "TAXI B Z C @41-12", "Z2", "Z")]
    [InlineData("41-12", "TAXI C Z B M1 1L", "Z", "C")]
    public void ARouteThatRunsTheWestEnd_HoldsShortOfItWhereItComesIn(string stand, string taxi, string holdShortOf, string comingAlong)
    {
        SfoGround ground = Sfo();
        TaxiRoute route = RouteOf(ground, stand, taxi);

        StretchEntry entry = Assert.Single(EntriesOf(ground.Layout, route));

        Assert.Equal(("West end", holdShortOf), (entry.Stretch.Name, entry.HoldShortOf));
        int held = route.Segments.FindIndex(segment => segment.ToNodeId == entry.HoldNode);
        Assert.True(IsOn(ground.Layout, entry.HoldNode, holdShortOf), $"node {entry.HoldNode} is not on {holdShortOf}");
        Assert.True(route.Segments[held].Edge.Edge.MatchesTaxiway(comingAlong), route.Segments[held].TaxiwayName);
        Assert.DoesNotContain(route.Segments.Take(held), segment => IsOn(ground.Layout, segment.ToNodeId, holdShortOf));
        Assert.DoesNotContain(route.Segments.Take(held + 1), segment => WestEndOn(ground.Layout).Moves.Contains(MoveOf(segment)));
    }

    [Theory]
    [InlineData("41-12", "TAXI C")]
    [InlineData("F21", "TAXI B Z Z2")]
    public void ARouteOffTheWestEnd_HoldsShortOfNothing(string stand, string taxi)
    {
        SfoGround ground = Sfo();

        Assert.Empty(EntriesOf(ground.Layout, RouteOf(ground, stand, taxi)));
    }

    /// <summary>Two edges of Z that lie outside the stretch, and a route over the node where Z2 meets Z that turns south there.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ARouteThatOnlyMeetsTheWestEndAtItsEnd_DoesNotRunIt(bool offZ2)
    {
        AirportGroundLayout layout = Sfo().Layout;
        GroundNode end = layout.Nodes[WestEndOn(layout).ToNode];
        GroundNode south = NextOn(end, "Z", node => !WestEndOn(layout).Nodes.Contains(node.Id));
        GroundNode[] driven = offZ2 ? [NextOn(end, "Z2", _ => true), end, south] : [end, south, NextOn(south, "Z", node => node.Id != end.Id)];

        Assert.Empty(EntriesOf(layout, RouteOver(driven)));
    }

    [Theory]
    [InlineData(The28sDepart, true)]
    [InlineData(The01sDepart, false)]
    public void TheWestEnd_IsBorrowedWhileA28Departs(string configuration, bool borrowed)
    {
        (AiRuleScope scope, AircraftState jet) = AskingOffE(configuration);
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;

        Assert.Equal(borrowed, StretchRows.IsBorrowed(scope, layout, Assert.Single(StretchRows.KnownAt(layout))));
    }

    [Fact]
    public void AnArrivalRoundTheWestEnd_WhileThe28sDepart_IsToldToHoldShortOfZ2()
    {
        (GroundBrainRun run, AircraftState jet) = TaxiedInFromE(The28sDepart);

        TaxiRoute? route = jet.Ground.AssignedTaxiRoute;
        Assert.True(route is not null, run.Issued);
        AiCommandRequest taxi = run.Timeline.Single(said => IsMove(said.Command)).Command;
        Assert.EndsWith(" HS Z2", taxi.Canonical);
        HoldShortPoint hold = Assert.Single(route.HoldShortPoints);
        StretchEntry entry = Assert.Single(EntriesOf(jet.Ground.Layout!, route));
        Assert.Equal((HoldShortReason.ExplicitHoldShort, entry.HoldNode, false), (hold.Reason, hold.NodeId, hold.IsCleared));
        Assert.Equal(["B", "Z", "C"], TaxiRouteFormatter.CleanTaxiwaySequence(route).Take(3));
    }

    [Fact]
    public void AnArrivalRoundTheWestEnd_WhileThe01sDepart_IsToldOfNoHoldShort()
    {
        (GroundBrainRun run, AircraftState jet) = TaxiedInFromE(The01sDepart);

        Assert.True(jet.Ground.AssignedTaxiRoute is not null, run.Issued);
        Assert.DoesNotContain("HS", run.Timeline.Single(said => IsMove(said.Command)).Command.Canonical);
        Assert.Empty(jet.Ground.AssignedTaxiRoute.HoldShortPoints);
    }

    /// <summary>The route remembered of the taxi, the command and the words said all hold at the one place.</summary>
    [Fact]
    public void TheHoldShort_IsInTheRouteRemembered_AndInTheWordsSaid()
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAtE(The28sDepart);
        double nowSeconds = engine.Scenario!.ElapsedSeconds;
        TaxiInRequested(jet, "41-12", nowSeconds - 60);
        var probe = new RuleProbe(engine, ground);
        var rule = new AnswerTaxiInRule();
        for (int second = 0; (second < 30) && (probe.Sink.Issued.Count == 0); second++)
        {
            rule.Evaluate(probe.Scope([jet], nowSeconds + second));
        }

        AiCommandRequest taxi = Assert.Single(probe.Sink.Issued);
        TaxiRoute remembered = probe.Memos[jet.Callsign].IssuedTaxi!.Route;
        PilotSpeechText? said = TransmissionWords.For(engine, taxi);
        Assert.True(engine.DispatchAiCommand(ground, jet.Callsign, taxi.Canonical).Success);
        AiTestFixture.TickUntil(engine, jet.Callsign, aircraft => aircraft.Ground.AssignedTaxiRoute is not null, 30);

        TaxiRoute installed = jet.Ground.AssignedTaxiRoute!;
        Assert.Equal(installed.Segments.Select(MoveOf), remembered.Segments.Select(MoveOf));
        Assert.Equal(Assert.Single(installed.HoldShortPoints).NodeId, Assert.Single(remembered.HoldShortPoints).NodeId);
        Assert.EndsWith(", hold short of Z2", said?.Terminal);
        Assert.EndsWith(", hold short of zulu two", said?.Tts);
    }

    /// <summary>
    /// From every stand and spot to each runway, and from each side of each runway to every stand and spot: wherever the route given runs
    /// the west end it holds at the entry of its row and at no other taxiway, and no other route holds.
    /// </summary>
    [Theory]
    [Trait("Category", "Nightly")]
    [InlineData("28L", false)]
    [InlineData("28R", false)]
    [InlineData("1L", false)]
    [InlineData("1R", false)]
    [InlineData("28L", true)]
    [InlineData("28R", true)]
    [InlineData("1L", true)]
    [InlineData("1R", true)]
    public void EveryRoute_HoldsWhereItComesToTheWestEnd_AndNowhereElse(string runway, bool arriving)
    {
        SfoGround ground = Sfo();
        ground.Engine.Scenario!.ControllerAi = Configured(The28sDepart);
        AiPositionConfig position = TestAiPositions.SfoGround(TestArtccConfig.LoadZoa()!);
        List<GroundNode> places =
        [
            .. ground
                .Layout.Nodes.Values.Where(node => (node.Name is not null) && (node.Type is GroundNodeType.Parking or GroundNodeType.Spot))
                .OrderBy(node => node.Id),
        ];
        List<string> wrong = [];
        int runs = 0;
        int others = 0;
        foreach ((AircraftState jet, TaxiGoal goal, string told) in arriving ? Arrivals(ground, places, runway) : Departures(ground, places, runway))
        {
            AiRuleScope scope = new RuleProbe(ground.Engine, position).Scope([jet], 0);
            if (GivenRoute(scope, jet, goal) is not { } given)
            {
                AddIf(wrong, GivenRoute(Under(ground, position, jet, The01sDepart), jet, goal) is not null, $"{told}: no words");
                ground.Engine.Scenario.ControllerAi = Configured(The28sDepart);
                continue;
            }

            StretchEntry? entry = EntriesOf(ground.Layout, given.Route).SingleOrDefault();
            List<int> holds = [.. given.Route.HoldShortPoints.Where(IsTaxiwayHold).Select(bar => bar.NodeId)];
            runs += (entry is null) ? 0 : 1;
            others += (entry is null) ? 1 : 0;
            bool right = (entry is null) ? (holds.Count == 0) && (given.HoldShortOf is null) : holds.SequenceEqual([entry.HoldNode]);
            string words = string.Join(' ', TaxiRouteFormatter.CleanTaxiwaySequence(given.Route));
            AddIf(wrong, !right, $"{told} by {words}: holds [{string.Join(' ', holds)}], entry {entry?.HoldShortOf}@{entry?.HoldNode}");
        }

        _output.WriteLine($"{runway} {(arriving ? "in" : "out")}: {runs} routes run the west end, {others} do not");
        Assert.NotEqual(0, others);
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong of {runs} and {others}:\n{string.Join('\n', wrong)}");
    }

    private static AiRuleScope Under(SfoGround ground, AiPositionConfig position, AircraftState jet, string configuration)
    {
        ground.Engine.Scenario!.ControllerAi = Configured(configuration);
        return new RuleProbe(ground.Engine, position).Scope([jet], 0);
    }

    private static (TaxiRoute Route, string? HoldShortOf)? GivenRoute(AiRuleScope scope, AircraftState jet, TaxiGoal goal)
    {
        var routes = new RouteService(scope);
        return ((routes.Find(new RouteQuery(jet.Callsign, goal, NoMoves, null)) is { } found) && (routes.Word(found) is { } worded))
            ? (routes.RouteOf(worded.Ticket), worded.HoldShortOf)
            : null;
    }

    /// <summary>A jet on each place, to the runway.</summary>
    private static IEnumerable<(AircraftState Jet, TaxiGoal Goal, string Told)> Departures(SfoGround ground, List<GroundNode> places, string runway)
    {
        foreach (GroundNode place in places)
        {
            AircraftState jet = Standing(ground, place, place.TrueHeading ?? new TrueHeading(0.0), PhaseAt(place));
            yield return (jet, new TaxiGoal(runway, null), $"{place.Name} to {runway}");
        }
    }

    /// <summary>A jet clear of the runway on each side of it, off its last exit there, to each place.</summary>
    private static IEnumerable<(AircraftState Jet, TaxiGoal Goal, string Told)> Arrivals(SfoGround ground, List<GroundNode> places, string end)
    {
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("SFO", end)!;
        var threshold = new LatLon(runway.ThresholdLatitude, runway.ThresholdLongitude);
        double Right(GroundNode node) => GeoMath.SignedCrossTrackDistanceNm(node.Position, threshold, runway.TrueHeading);
        foreach (bool right in new[] { false, true })
        {
            GroundNode bar = ground
                .Layout.GetRunwayHoldShortNodes(end)
                .Where(node => (Right(node) > 0.0) == right)
                .OrderByDescending(node => GeoMath.AlongTrackDistanceNm(node.Position, threshold, runway.TrueHeading))
                .ThenBy(node => node.Id)
                .First();
            GroundNode clear = bar.Edges.Select(edge => edge.OtherNode(bar)).MaxBy(node => Math.Abs(Right(node)))!;
            string exit = bar.Edges.Select(edge => edge.TaxiwayName).First(name => !name.StartsWith("RWY", StringComparison.Ordinal));
            var heading = new TrueHeading(GeoMath.BearingTo(bar.Position, clear.Position));
            AircraftState jet = Standing(ground, clear, heading, new HoldingAfterExitPhase(end, exit, null, null));
            foreach (GroundNode place in places.Where(place => place.Type == GroundNodeType.Parking))
            {
                yield return (jet, new TaxiGoal(null, place.Name), $"off {end} at {exit} to {place.Name}");
            }
        }
    }

    private static Phase PhaseAt(GroundNode place) => (place.Type == GroundNodeType.Parking) ? new AtParkingPhase() : new HoldingInPositionPhase();

    /// <summary>A jet of its own on the map, in no world: only its position is read.</summary>
    private static AircraftState Standing(SfoGround ground, GroundNode at, TrueHeading heading, Phase phase)
    {
        var aircraft = new AircraftState
        {
            Callsign = "UAL1",
            AircraftType = "B738",
            Position = at.Position,
            TrueHeading = heading,
            IsOnGround = true,
            AirportId = "SFO",
            Phases = new PhaseList(),
        };
        aircraft.Ground.Layout = ground.Layout;
        aircraft.Phases.Add(phase);
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, ground.Layout));
        return aircraft;
    }

    private SfoGround Sfo() => SfoGroundHarness.Build(_output, AutoCrossRunwayMode.Off)!.Value;

    private static StretchOnMap WestEndOn(AirportGroundLayout layout) =>
        StretchRows.OnMap(layout, Assert.Single(StretchRows.KnownAt(layout))) ?? throw new InvalidOperationException("no west end on the map");

    private static IReadOnlyList<StretchEntry> EntriesOf(AirportGroundLayout layout, TaxiRoute route) =>
        StretchRows.EntriesOf(layout, route, StretchRows.KnownAt(layout));

    /// <summary>The route the command gives a jet on the stand.</summary>
    private static TaxiRoute RouteOf(SfoGround ground, string stand, string taxi)
    {
        AircraftState jet = SfoGroundHarness.SpawnParked(ground, "UAL1", "B738", stand);
        TaxiCommand command = Assert.IsType<TaxiCommand>(Assert.Single(CommandParser.ParseCompound(taxi).Value!.Blocks).Commands[0]);
        GroundCommandHandler.TaxiDispatch dispatch = TaxiInstruction.DispatchOf(ground.Engine.Scenario!, ground.Engine.World);
        return GroundCommandHandler.ResolveTaxiRoute(jet, command, ground.Layout, dispatch)
            ?? throw new InvalidOperationException($"{taxi} gives no route from {stand}");
    }

    private static TaxiRoute RouteOver(GroundNode[] nodes) =>
        new() { Segments = [.. nodes.Zip(nodes.Skip(1), SegmentBetween)], HoldShortPoints = [] };

    private static TaxiRouteSegment SegmentBetween(GroundNode from, GroundNode to)
    {
        IGroundEdge edge = from.Edges.First(edge => edge.OtherNode(from).Id == to.Id);
        return new TaxiRouteSegment { Edge = edge.Directed(from, to), TaxiwayName = edge.TaxiwayName };
    }

    private static GroundNode NextOn(GroundNode node, string taxiway, Func<GroundNode, bool> wanted) =>
        node.Edges.OfType<GroundEdge>().Where(edge => edge.MatchesTaxiway(taxiway)).Select(edge => edge.OtherNode(node)).First(wanted);

    private static bool IsOn(AirportGroundLayout layout, int node, string taxiway) =>
        layout.Nodes.TryGetValue(node, out GroundNode? at) && at.Edges.Any(edge => edge.MatchesTaxiway(taxiway));

    private static (int From, int To) MoveOf(TaxiRouteSegment segment) => (segment.FromNodeId, segment.ToNodeId);

    private static bool IsTaxiwayHold(HoldShortPoint bar) =>
        (bar.Reason == HoldShortReason.ExplicitHoldShort) && !bar.IsCleared && !HoldingShortPhase.ProtectsRunway(bar);

    private static void AddIf(List<string> wrong, bool isWrong, string told)
    {
        if (isWrong)
        {
            wrong.Add(told);
        }
    }

    private static (AiRuleScope Scope, AircraftState Jet) AskingOffE(string configuration)
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAtE(configuration);
        return (new RuleProbe(engine, ground).Scope([jet], engine.Scenario!.ElapsedSeconds), jet);
    }

    /// <summary>The arrival stopped on E, given its taxi to 41-12 and driving it.</summary>
    private static (GroundBrainRun Run, AircraftState Jet) TaxiedInFromE(string configuration)
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAtE(configuration);
        double nowSeconds = engine.Scenario!.ElapsedSeconds;
        TaxiInRequested(jet, "41-12", nowSeconds);
        var run = new GroundBrainRun(engine, ground, [jet], 1);
        for (int second = 1; (second < 60) && (jet.Ground.AssignedTaxiRoute is null); second++)
        {
            run.Tick(nowSeconds + second);
        }

        return (run, jet);
    }

    /// <summary>
    /// Local works and says nothing: Ground asks once the jet is within the pre-clear distance, the jet stops at Z2, and Ground asks again
    /// after two minutes with one anomaly. It is never released.
    /// </summary>
    [Fact]
    public void WithNoAnswer_TheJetHoldsAtZ2_AndIsAskedForAgain()
    {
        CabRun run = Taxiing(ground => [new GroundBrain(ground)], towerWorked: true);
        run.Until(() => run.Said.Count > 0, 600);
        AssertSaid(run, 0, "[AI-COORD] SFO_GND requests the west end for UAL4607");
        double firstAsked = run.Now;
        PendingHoldShort ahead = TaxiRouteProgress.NextUnclearedTaxiwayHold(run.Jet, run.Jet.Ground.Layout)!;
        Assert.InRange(ahead.DistanceFt, 1.0, RunwayCrossingRule.PreClearDistanceFt);

        run.Until(() => run.Jet.Phases?.CurrentPhase is HoldingShortPhase, 90);
        Assert.Equal((ahead.Point.NodeId, "Z2"), (HeldAt(run.Jet).NodeId, HeldAt(run.Jet).TargetName));
        run.Until(() => run.Said.Count > 1, 150);
        run.For(200 - (int)(run.Now - firstAsked));

        Assert.Equal(["[AI-COORD] SFO_GND requests the west end for UAL4607", "[AI-COORD] SFO_GND requests the west end for UAL4607"], run.Said);
        Assert.Equal(RunwayCrossingRule.CoordinationTimeoutSeconds, run.SaidAt[1] - run.SaidAt[0]);
        AiAnomalyEvent opened = Assert.Single(run.Anomalies, IsUnanswered);
        Assert.Equal(run.Jet.Callsign, opened.SubjectKey);
        Assert.Contains("West end requested at", opened.Detail);
        Assert.DoesNotContain("RES", run.Issued);
        Assert.IsType<HoldingShortPhase>(run.Jet.Phases?.CurrentPhase);
    }

    [Fact]
    public void WithNobodyOnLocal_AndNoDeparture_TheJetIsReleasedBeforeItStops()
    {
        CabRun run = Taxiing(ground => [new GroundBrain(ground)], towerWorked: false);
        int node = Assert.Single(run.Jet.Ground.AssignedTaxiRoute!.HoldShortPoints).NodeId;
        bool stopped = false;
        run.Until(
            () =>
            {
                stopped |= run.Jet.Phases?.CurrentPhase is HoldingShortPhase;
                return run.Jet.Ground.AssignedTaxiRoute!.SegmentIndexAhead(node) == int.MaxValue;
            },
            900
        );

        Assert.False(stopped);
        Assert.Equal(["RES"], run.Issued.Where(command => command == "RES"));
        Assert.Empty(run.Said);
    }

    [Fact]
    public void WithNobodyOnLocal_ADepartureClearedOn28L_KeepsTheJetAtZ2()
    {
        CabRun run = Taxiing(ground => [new GroundBrain(ground)], towerWorked: false);
        run.World.Add(DepartureOn("28L", WestEndDoing.ClearedForTakeoff, run.Jet.Ground.Layout!));

        run.Until(() => run.Jet.Phases?.CurrentPhase is HoldingShortPhase, 900);
        run.For(60);

        Assert.DoesNotContain("RES", run.Issued);
    }

    /// <summary>A person's own release ends the request, and so does a taxi that no longer holds there.</summary>
    [Theory]
    [InlineData("RES")]
    [InlineData("TAXI Z C @41-12")]
    public void APersonsReleaseOrTaxi_EndsTheRequest(string typed)
    {
        CabRun run = HeldAtZ2(ground => [new GroundBrain(ground)]);
        Assert.False(run.Bus.Stretches.IsEmpty);

        CommandResult result = run.Engine.SendCommand(run.Jet.Callsign, typed);
        Assert.True(result.Success, result.Message);
        run.For(20);

        Assert.True(run.Bus.Stretches.IsEmpty);
        Assert.Single(run.Said);
    }

    [Fact]
    public void AJetGroundNoLongerWorks_LeavesTheLedger()
    {
        CabRun run = HeldAtZ2(ground => [new GroundBrain(ground)]);
        Assert.False(run.Bus.Stretches.IsEmpty);
        int hold = HeldAt(run.Jet).NodeId;

        run.Jet.LiveTraffic = new AircraftLiveTraffic();
        run.For(1);

        Assert.Contains(run.Jet, run.World);
        Assert.Empty(run.Scope().Jurisdiction);
        Assert.NotNull(AiCoordinationBus.UnclearedTaxiwayHold(run.Jet, hold));
        Assert.True(run.Bus.Stretches.IsEmpty);
    }

    /// <summary>A person's taxi that holds at the same place is asked for and released as Ground's own is.</summary>
    [Fact]
    public void APersonsTaxiThatHoldsShortOfZ2_IsAskedForAndReleased()
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAtE(The28sDepart);
        CommandResult typed = engine.SendCommand(jet.Callsign, "TAXI B Z C @41-12 HS Z2");
        Assert.True(typed.Success, typed.Message);
        var run = new CabRun(engine, jet, [new GroundBrain(ground), new LocalBrain(SfoTower())], [ground, SfoTower()]);
        HoldShortPoint hold = Assert.Single(jet.Ground.AssignedTaxiRoute!.HoldShortPoints);
        Assert.Equal(Assert.Single(EntriesOf(jet.Ground.Layout!, jet.Ground.AssignedTaxiRoute)).HoldNode, hold.NodeId);

        run.Until(() => hold.IsCleared, 900);

        Assert.Equal(["[AI-COORD] SFO_GND requests the west end for UAL4607", "[AI-COORD] SFO_TWR approves the west end for UAL4607"], run.Said);
        Assert.Equal(["RES"], run.Issued);
    }

    /// <summary>After everything asked is forgotten, the same hold is asked for again, once.</summary>
    [Fact]
    public void AfterAClear_TheSameHoldIsAskedForAgain()
    {
        CabRun run = HeldAtZ2(ground => [new GroundBrain(ground)]);
        run.Bus.Clear();

        run.For(30);

        Assert.Equal(2, run.Said.Count);
        Assert.Single(run.Bus.Stretches.OpenRequests("SFO"));
    }

    /// <summary>An aircraft has one claim, for the hold its route meets first: a release names no hold, so it would clear the wrong one.</summary>
    [Theory]
    [InlineData(true, QueuedRequestKind.Crossing)]
    [InlineData(false, QueuedRequestKind.Stretch)]
    public void ARunwayBarAndTheWestEnd_MakeOneClaim_ForTheFirst(bool barFirst, QueuedRequestKind expected)
    {
        CabRun run = Taxiing(ground => [new GroundBrain(ground)], towerWorked: true);
        TaxiRoute route = run.Jet.Ground.AssignedTaxiRoute!;
        int hold = route.SegmentIndexAhead(Assert.Single(route.HoldShortPoints).NodeId);
        run.Until(() => route.RemainingDistanceFt(run.Jet.Position, hold + 1) < 480.0, 900);
        int bar = barFirst ? hold - 1 : hold + 1;
        route.HoldShortPoints.Add(
            new HoldShortPoint
            {
                NodeId = route.Segments[bar].ToNodeId,
                Reason = HoldShortReason.RunwayCrossing,
                TargetName = "28L/10R",
            }
        );

        GroundRequestQueue queue = run.Scope().GroundQueue;

        QueuedRequest claim = Assert.Single(queue.Entries);
        Assert.Equal((expected, 1), (claim.Kind, claim.EffectiveTier));
    }

    [Fact]
    public void AJetStoppedAtTheWestEnd_RanksAsOneStoppedAtACrossing()
    {
        CabRun run = HeldAtZ2(ground => [new GroundBrain(ground)]);

        QueuedRequest claim = Assert.Single(run.Scope().GroundQueue.Entries);

        Assert.Equal((QueuedRequestKind.Stretch, 2, 0.0), (claim.Kind, claim.EffectiveTier, claim.BarDistanceFt));
    }

    /// <summary>What a departure does when the jet asks: Local lets it through only when none is cleared, rolling, or airborne short of Z.</summary>
    [Theory]
    [InlineData(null, null, true)]
    [InlineData("28L", WestEndDoing.ClearedForTakeoff, false)]
    [InlineData("28R", WestEndDoing.Rolling, false)]
    [InlineData("28L", WestEndDoing.AirborneShortOfZ, false)]
    [InlineData("28R", WestEndDoing.AirbornePastZ, true)]
    [InlineData("28L", WestEndDoing.LinedUpAndWaiting, true)]
    public void Local_LetsTheJetThrough_WhenNoDepartureIsInTheWay(string? runway, WestEndDoing? doing, bool approved)
    {
        CabRun run = Taxiing(ground => [new GroundBrain(ground), new LocalBrain(SfoTower())], towerWorked: true);
        if (runway is not null)
        {
            run.World.Add(DepartureOn(runway, doing!.Value, run.Jet.Ground.Layout!));
        }

        run.Until(() => run.Said.Count > 0, 600);
        double asked = run.Now;
        run.For(60);

        string[] approval = approved ? ["[AI-COORD] SFO_TWR approves the west end for UAL4607"] : [];
        Assert.Equal(["[AI-COORD] SFO_GND requests the west end for UAL4607", .. approval], run.Said);
        Assert.Equal(approved ? 1 : 0, run.Issued.Count(command => command == "RES"));
        if (approved)
        {
            Assert.True(run.SaidAt[1] > asked, "approved with no think time");
        }
    }

    [Fact]
    public void AnApproval_IsTakenBack_WhenADepartureIsClearedBeforeTheRelease()
    {
        CabRun run = Taxiing(ground => [new GroundBrain(ground), new LocalBrain(SfoTower())], towerWorked: true);
        run.Until(() => run.Said.Count > 1, 600);
        Assert.DoesNotContain("RES", run.Issued);

        run.World.Add(DepartureOn("28L", WestEndDoing.ClearedForTakeoff, run.Jet.Ground.Layout!));
        run.For(20);

        Assert.Equal("[AI-COORD] SFO_TWR takes back the west end for UAL4607", run.Said[^1]);
        Assert.Equal(3, run.Said.Count);
        Assert.DoesNotContain("RES", run.Issued);
    }

    /// <summary>
    /// A departure for 28L held short of the west end itself, its takeoff clearance stored for the taxi, is in nobody's way: it cannot take
    /// off before it is let through.
    /// </summary>
    [Fact]
    public void AJetHeldAtTheWestEnd_IsNotInItsOwnWay()
    {
        CabRun run = Taxiing(ground => [new GroundBrain(ground)], towerWorked: false);
        run.Jet.Phases!.DepartureRunway = Runway("28L");
        run.Jet.Phases.DepartureClearance = Clearance(ClearanceType.ClearedForTakeoff);

        run.Until(() => run.Issued.Contains("RES") || (run.Jet.Phases?.CurrentPhase is HoldingShortPhase), 900);

        Assert.True(RunwayClearance.IsClearedForTakeoff(run.Jet, Runway("28L")));
        Assert.Contains("RES", run.Issued);
    }

    /// <summary>The 28s stop departing while the jet holds: it is released once, unasked, with nobody answering for Local.</summary>
    [Fact]
    public void The28sStopDeparting_TheHeldJetIsReleased_Once()
    {
        (SimulationEngine engine, AircraftState jet, List<string> said) = HeldInTheRoom(position => new ObserverBrain(position));
        int asked = said.Count;
        engine.World.RemoveAircraft(DepartureCallsign);

        engine.Scenario!.ControllerAi = Configured(The01sDepart);
        engine.ControllerAi!.RunwayInUse.Clear();
        AiTestFixture.Tick(engine, 60);

        Assert.Equal(1, ReleasesOf(engine));
        Assert.Equal(asked, said.Count);
        Assert.IsNotType<HoldingShortPhase>(jet.Phases?.CurrentPhase);
        AiTestFixture.Tick(engine, 120);
        Assert.Equal(1, ReleasesOf(engine));
    }

    [Fact]
    public void AnInstructorsHoldShortOfZ2_WhileThe01sDepart_StaysTheInstructors()
    {
        (SimulationEngine engine, AircraftState jet, List<string> said) = InTheRoom(The01sDepart, position => new ObserverBrain(position));
        AiTestFixture.TickUntil(engine, jet.Callsign, aircraft => aircraft.Ground.AssignedTaxiRoute is not null, 60);
        CommandResult typed = engine.SendCommand(jet.Callsign, "HS Z2");
        Assert.True(typed.Success, typed.Message);

        AiTestFixture.TickUntil(engine, jet.Callsign, aircraft => aircraft.Phases?.CurrentPhase is HoldingShortPhase, 900);
        AiTestFixture.Tick(engine, 180);

        Assert.IsType<HoldingShortPhase>(jet.Phases?.CurrentPhase);
        Assert.Equal(0, ReleasesOf(engine));
        Assert.Empty(said);
    }

    [Fact]
    public void AfterARewindToWhileItHeld_TheRequestIsMadeAgain_AndTheReleaseFollows()
    {
        (SimulationEngine engine, AircraftState jet, List<string> said) = HeldInTheRoom(position => new LocalBrain(position));
        Assert.Equal(["[AI-COORD] SFO_GND requests the west end for UAL4607"], said);
        StateSnapshotDto held = engine.CaptureSnapshot();
        AiTestFixture.Tick(engine, 10);

        engine.RestoreFromSnapshot(held);
        Assert.True(engine.ControllerAi!.Coordination.Stretches.IsEmpty);
        engine.World.RemoveAircraft(DepartureCallsign);
        said.Clear();
        AiTestFixture.TickUntil(engine, jet.Callsign, aircraft => aircraft.Phases?.CurrentPhase is TaxiingPhase, 90);

        Assert.Equal(["[AI-COORD] SFO_GND requests the west end for UAL4607", "[AI-COORD] SFO_TWR approves the west end for UAL4607"], said);
        Assert.Equal(1, ReleasesOf(engine));
    }

    /// <summary>
    /// The same run twice is the same byte for byte: the jet waits over three minutes at Z2 for a departure, which draws the one warning of
    /// the unanswered request and none of a stuck or a long-waiting aircraft, and is let through once that has gone.
    /// </summary>
    [Fact]
    public void TheSameRunTwice_IsTheSameByteForByte()
    {
        List<AiAnomalyEvent> anomalies = [];
        (string Actions, string Anomalies, string Said, string Snapshot) first = WholeRun(anomalies);
        (string Actions, string Anomalies, string Said, string Snapshot) second = WholeRun([]);

        Assert.EndsWith("[AI-COORD] SFO_TWR approves the west end for UAL4607", first.Said);
        Assert.Contains("RES", first.Actions);
        Assert.Single(anomalies, IsUnanswered);
        Assert.DoesNotContain(anomalies, anomaly => anomaly.Kind is AiAnomalyKind.StuckAircraft or AiAnomalyKind.LongWait);
        Assert.Equal(first, second);
    }

    private static bool IsUnanswered(AiAnomalyEvent anomaly) =>
        anomaly is { Kind: AiAnomalyKind.CoordinationTimeout, Event: AiAnomalyEventKind.Opened };

    private static (string Actions, string Anomalies, string Said, string Snapshot) WholeRun(List<AiAnomalyEvent> anomalies)
    {
        (SimulationEngine engine, AircraftState jet, List<string> said) = HeldInTheRoom(position => new LocalBrain(position));
        void Tick()
        {
            AiTestFixture.Tick(engine, 1);
            anomalies.AddRange(engine.Scenario!.AiAnomalies.Drain());
        }

        for (int second = 0; second < 200; second++)
        {
            Tick();
        }

        Assert.IsType<HoldingShortPhase>(jet.Phases?.CurrentPhase);
        engine.World.RemoveAircraft(DepartureCallsign);
        for (int second = 0; second < 120; second++)
        {
            Tick();
        }

        return (
            JsonSerializer.Serialize(engine.Scenario!.ActionLog, RecordingJsonOptions.Default),
            JsonSerializer.Serialize(anomalies, RecordingJsonOptions.Default),
            string.Join('\n', said),
            CrossingCoordinationE2ETests.SnapshotOf(engine)
        );
    }

    private static HoldShortPoint HeldAt(AircraftState jet) => Assert.IsType<HoldingShortPhase>(jet.Phases?.CurrentPhase).HoldShort;

    private static void AssertSaid(CabRun run, int index, string line) => Assert.Equal(line, run.Said.ElementAtOrDefault(index));

    private static int ReleasesOf(SimulationEngine engine) =>
        engine.Scenario!.ActionLog.OfType<RecordedCommand>().Count(action => action.Command.StartsWith("RES", StringComparison.Ordinal));
}
