using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// The route check on real layouts, no AI running: how a candidate taxi route meets another aircraft's route still ahead, and the
/// explicit taxi text built from a route.
/// </summary>
public class TaxiRouteConflictTests
{
    private const string Asker = "SWA200";
    private const string Arrival = "SWA100";
    private const string ToRunway30 = "TAXI T U W W1 30";
    private const string SaidToRunway30 = "TAXI T U W 30";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public TaxiRouteConflictTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void HeadOnOnU_IsFound()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState arrival = ArrivalOverU(oak);
        TaxiConflict conflict = Assert.Single(ConflictsOf(oak, AskerAtTS1(oak), arrival, 0));
        Assert.Equal(TaxiConflictKind.HeadOn, conflict.Kind);
        Assert.Equal(Arrival, conflict.Traffic.Callsign);
        Assert.InRange(conflict.AlongFt, 1700.0, 2000.0);
    }

    [Fact]
    public void TrafficFor_WithALayoutTheAskerIsNotOn_Throws()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState asker = AskerAtTS1(oak);
        AiRuleScope scope = ScopeOf(oak, asker);
        AirportGroundLayout elsewhere = SfoLayout();

        ArgumentException thrown = Assert.Throws<ArgumentException>(() => TaxiRouteConflicts.TrafficFor(scope, asker, elsewhere));

        Assert.Equal("layout", thrown.ParamName);
    }

    [Fact]
    public void PassedSegments_NeverCount()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState arrival = ArrivalOverU(oak);
        TaxiRoute route = arrival.Ground.AssignedTaxiRoute!;
        int onTe = route.Segments.FindIndex(segment => segment.TaxiwayName == "TE");
        Assert.True(onTe > 0, $"{Arrival}'s route never drives TE: {route.ToSummary()}");
        route.CurrentSegmentIndex = onTe;
        Assert.Empty(ConflictsOf(oak, AskerAtTS1(oak), arrival, 0));
    }

    [Fact]
    public void SameWay_IsNoConflict()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState ahead = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Arrival, oak.At("T", "S"), oak.At("U", "T"));
        Taxi(oak, ahead, ToRunway30);
        Assert.Empty(ConflictsOf(oak, AskerAtTS1(oak), ahead, 0));
    }

    [Fact]
    public void MergeAtW_IsAJunction()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState merging = HoldingOnTheTaxiway(oak.Engine, oak.Layout, "FDX100", oak.At("W", "B"), oak.At("U", "W"));
        Taxi(oak, merging, "TAXI W W1 30");
        TaxiConflict conflict = Assert.Single(ConflictsOf(oak, AskerAtTS1(oak), merging, 0));
        Assert.Equal(TaxiConflictKind.Junction, conflict.Kind);
    }

    [Fact]
    public void HeadOnFarApartInTime_IsNoConflict()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState arrival = ArrivalOverU(oak);
        Assert.DoesNotContain(ConflictsOf(oak, AskerAtTS1(oak), arrival, 600), conflict => conflict.Kind == TaxiConflictKind.HeadOn);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StoppedFacingTheAsker_OccupiesTheTaxiway_FacingAwayDoesNot(bool facingTheAsker)
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        LatLon toward = facingTheAsker ? oak.At("T", "S1") : oak.At("U", "T");
        AircraftState stopped = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Arrival, oak.At("T", "S"), toward);
        IReadOnlyList<TaxiConflict> conflicts = ConflictsOf(oak, AskerAtTS1(oak), stopped, 0);
        if (facingTheAsker)
        {
            Assert.Equal(TaxiConflictKind.Occupied, Assert.Single(conflicts).Kind);
        }
        else
        {
            Assert.Empty(conflicts);
        }
    }

    /// <summary>
    /// An aircraft on its takeoff roll at the runway crossing of the candidate is the runway crossing's business, not the route
    /// check's; stopped on the taxiway it exited onto, facing the asker, it is in the way.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnTheRunwayAtTheCrossing_IsNoConflict_StoppedOnTheExitTaxiwayIs(bool rolling)
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        GroundNode stand = GroundNodeOf(oak.Layout.FindParkingByName("SIG1"), "stand SIG1");
        GroundNode end = GroundNodeOf(oak.Layout.FindIntersectionNode("T", "S1"), "T/S1 intersection");
        TaxiRoute candidate = FindRoute(oak.Layout, stand, end);
        int crossing = candidate.Segments.FindIndex(segment => segment.Edge.ToNode.Edges.Exists(edge => edge.IsRunwayCenterline));
        Assert.True(crossing > 0, "the route crosses no runway");
        GroundNode onRunway = candidate.Segments[crossing].Edge.ToNode;
        double along = GeoMath.BearingTo(candidate.Segments[crossing].Edge.FromNode.Position, onRunway.Position);
        GroundNode pastRunway = candidate
            .Segments.Skip(crossing + 1)
            .Select(segment => segment.Edge.ToNode)
            .First(node => GeoMath.DistanceNm(onRunway.Position, node.Position) * GeoMath.FeetPerNm > 300.0);
        GroundNode downRunway = onRunway
            .Edges.Where(edge => edge.IsRunwayCenterline)
            .Select(edge => edge.OtherNode(onRunway))
            .MaxBy(node => GeoMath.AbsBearingDifference(GeoMath.BearingTo(onRunway.Position, node.Position), along))!;

        AircraftState asker = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Asker, stand.Position, candidate.Segments[0].Edge.ToNode.Position);
        AircraftState other = rolling
            ? HoldingOnTheTaxiway(oak.Engine, oak.Layout, Arrival, onRunway.Position, downRunway.Position)
            : HoldingOnTheTaxiway(oak.Engine, oak.Layout, Arrival, pastRunway.Position, onRunway.Position);
        other.Phases = new PhaseList();
        other.Phases.Add(rolling ? new TakeoffPhase() : new HoldingAfterExitPhase());

        AiRuleScope scope = ScopeOf(oak, asker, other);
        IReadOnlyList<GroundTraffic> traffic = TaxiRouteConflicts.TrafficFor(scope, asker, oak.Layout);
        IReadOnlyList<TaxiConflict> conflicts = TaxiRouteConflicts.Find(oak.Layout, asker, candidate, traffic, 0);
        if (rolling)
        {
            Assert.Empty(conflicts);
        }
        else
        {
            Assert.Equal(TaxiConflictKind.Occupied, Assert.Single(conflicts).Kind);
        }
    }

    /// <summary>
    /// A taxi AI Ground issued long ago, and an RPO's TAXI now waiting out the pilot's reaction: the waiting command is not the AI's,
    /// so the old route is not reported for it.
    /// </summary>
    [Fact]
    public void AnRpoTaxiPending_DoesNotReviveTheOldIssuedTaxi()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AircraftState asker = AskerAtTS1(oak);
        AircraftState other = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Arrival, oak.At("W", "B"), oak.At("U", "W"));
        var probe = new RuleProbe(oak.Engine, oak.Ground);
        AiRuleScope scope = probe.Scope([asker, other], oak.Engine.Scenario!.ElapsedSeconds);
        TaxiRoute old = Resolve(scope, other, oak.Layout, "TAXI W U TE @29");
        scope.MemoFor(other).IssuedTaxi = new IssuedTaxi(old, TaxiDestination.ToParking("29"), scope.Now - 1000.0, null, null);
        CompoundCommand typed = CommandParser.ParseCompound("TAXI W W1 30").Value!;
        other.DeferredDispatches.Add(new DeferredDispatch(5.0, typed) { IsReactionDelay = true });

        GroundTraffic entry = Assert.Single(TaxiRouteConflicts.TrafficFor(scope, asker, oak.Layout));
        Assert.Null(entry.Route);
    }

    [Fact]
    public void SfoSingleLaneAlley_IsHeadOn()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AirportGroundLayout layout = SfoLayout();
        GroundNode spot = layout.FindSpotNodeByName("23")!;
        GroundNode c9 = layout.FindParkingByName("C9")!;
        GroundNode c7 = layout.FindParkingByName("C7")!;
        AircraftState asker = AtSfo(engine, layout, Asker, c9.Position, spot.Position);
        AircraftState inbound = AtSfo(engine, layout, Arrival, spot.Position, c7.Position);
        TaxiRoute candidate = FindRoute(layout, c9, spot);
        inbound.Ground.AssignedTaxiRoute = FindRoute(layout, spot, c7);
        Assert.Contains(candidate.Segments, OnT5B);
        Assert.Contains(inbound.Ground.AssignedTaxiRoute.Segments, OnT5B);

        AiRuleScope scope = new RuleProbe(engine, TestAiPositions.SfoGround(_zoa)).Scope([asker, inbound], engine.Scenario!.ElapsedSeconds);
        AirportGroundLayout shared = scope.Tick.LayoutFor(asker)!;
        IReadOnlyList<GroundTraffic> traffic = TaxiRouteConflicts.TrafficFor(scope, asker, shared);
        TaxiConflict conflict = Assert.Single(TaxiRouteConflicts.Find(shared, asker, candidate, traffic, 0));
        Assert.Equal(TaxiConflictKind.HeadOn, conflict.Kind);

        static bool OnT5B(TaxiRouteSegment segment) => segment.TaxiwayName.Contains("T5B", StringComparison.Ordinal);
    }

    [Fact]
    public void TaxiInstruction_Spot2OnM2_LeavesM2Out() => AssertM2Text("2", "TAXI B M1 1L");

    [Fact]
    public void TaxiInstruction_Spot4OnM2_NamesM2() => AssertM2Text("4", "TAXI M2 B M1 1L");

    [Theory]
    [InlineData("S1", true)]
    [InlineData("S", true)]
    [InlineData("gate 15", false)]
    public void TaxiInstruction_NeverResolvesToAnotherRoute(string onT, bool namesT)
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        LatLon at = (onT == "gate 15") ? Gate15OnT(oak.Layout).Position : oak.At("T", onT);
        AircraftState aircraft = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Asker, at, oak.At("U", "T"));
        AiRuleScope scope = ScopeOf(oak, aircraft);
        var planned = new PlannedTaxi(Resolve(scope, aircraft, oak.Layout, ToRunway30), TaxiDestination.ToRunway("30"));
        ExplicitTaxi text = Assert.IsType<ExplicitTaxi>(TaxiInstruction.For(scope, aircraft, oak.Layout, planned));
        if (namesT)
        {
            Assert.Equal(SaidToRunway30, text.Canonical);
        }

        List<string> driven = TaxiRouteFormatter.CleanTaxiwaySequence(text.Resolved);
        Assert.Contains("U", driven);
        Assert.DoesNotContain("B", driven);
    }

    /// <summary>
    /// The numbered connector onto the approach end of a runway is left out of the words when the route stays the same (7110.65
    /// 3-7-2); a connector onto an intersection, a lettered last taxiway and a stand's last taxiway stay named, and so does
    /// SFO's M1, whose taxiway before it is not the one it is a variant of.
    /// </summary>
    [Theory]
    [InlineData("OAK", "T/S1", "U/T", "TAXI T U W W1 30", "TAXI T U W 30")]
    [InlineData("OAK", "W/B", "W/W1", "TAXI W W1 30", "TAXI W 30")]
    [InlineData("OAK", "T/S1", "U/T", "TAXI T U W W3 30", "TAXI T U W3 30")]
    [InlineData("OAK", "W/B", "W/W1", "TAXI W W3 30", "TAXI W W3 30")]
    [InlineData("OAK", "D/C", "C/B", "TAXI C B 28R", "TAXI C B 28R")]
    [InlineData("SFO", "A/T5B", "A/M1", "TAXI A A1 1R", "TAXI A 1R")]
    [InlineData("SFO", "A/T5B", "A/M1", "TAXI A M M1 1L", "TAXI A M1 1L")]
    [InlineData("OAK", "W/W5", "W/B", "TAXI W B B3 @FDX1", "TAXI W B B3 @FDX1")]
    public void TaxiInstruction_ToARunway_LeavesOutTheFullLengthConnector(string airport, string at, string toward, string command, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        AirportGroundLayout layout = (airport == "OAK") ? oak.Layout : SfoLayout();
        LatLon from = CrossingOf(layout, at);
        AircraftState aircraft = HoldingOnTheTaxiway(oak.Engine, layout, Asker, from, CrossingOf(layout, toward));
        aircraft.AirportId = airport;
        AiRuleScope scope = ScopeOf(oak, aircraft);
        string token = command[(command.LastIndexOf(' ') + 1)..];
        TaxiDestination to = token.StartsWith('@') ? TaxiDestination.ToParking(token[1..]) : TaxiDestination.ToRunway(token);
        var planned = new PlannedTaxi(Resolve(scope, aircraft, layout, command), to);
        Assert.Equal(expected, TaxiInstruction.For(scope, aircraft, layout, planned)?.Canonical);

        static LatLon CrossingOf(AirportGroundLayout layout, string taxiways)
        {
            string[] names = taxiways.Split('/');
            return GroundNodeOf(layout.FindIntersectionNode(names[0], names[1]), $"{taxiways} intersection").Position;
        }
    }

    /// <summary>On W just short of W1, where the current-taxiway rule would leave W out: W is what stays.</summary>
    [Fact]
    public void TaxiInstruction_OnWShortOfTheConnector_NamesWNotTheConnector()
    {
        if (_zoa is null)
        {
            return;
        }

        Oak oak = NewOak();
        GroundNode junction = GroundNodeOf(oak.Layout.FindIntersectionNode("W", "W1"), "W/W1 intersection");
        GroundNode along = junction.Edges.OfType<GroundEdge>().Single(edge => edge.MatchesTaxiway("W")).OtherNode(junction);
        var back = new TrueHeading(GeoMath.BearingTo(junction.Position, along.Position));
        LatLon from = GeoMath.ProjectPoint(junction.Position, back, 700.0 / GeoMath.FeetPerNm);
        AircraftState aircraft = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Asker, from, junction.Position);
        AiRuleScope scope = ScopeOf(oak, aircraft);
        var planned = new PlannedTaxi(Resolve(scope, aircraft, oak.Layout, "TAXI W W1 30"), TaxiDestination.ToRunway("30"));

        Assert.Equal("TAXI W 30", TaxiInstruction.For(scope, aircraft, oak.Layout, planned)?.Canonical);
    }

    /// <summary>The text of <c>TAXI M2 B M1 1L</c>'s route for a B738 on SFO's <paramref name="spot"/>, facing down M2 to B.</summary>
    private void AssertM2Text(string spot, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AirportGroundLayout layout = SfoLayout();
        GroundNode node = layout.FindSpotNodeByName(spot)!;
        GroundNode b = layout.FindIntersectionNode("M2", "B", node.Position)!;
        AircraftState aircraft = AtSfo(engine, layout, Asker, node.Position, b.Position);
        AiRuleScope scope = new RuleProbe(engine, TestAiPositions.SfoGround(_zoa)).Scope([aircraft], engine.Scenario!.ElapsedSeconds);
        var planned = new PlannedTaxi(Resolve(scope, aircraft, layout, "TAXI M2 B M1 1L"), TaxiDestination.ToRunway("1L"));
        Assert.Equal(expected, TaxiInstruction.For(scope, aircraft, layout, planned)?.Canonical);
    }

    /// <summary>OAK in an engine: its layout as the engine resolves it, so aircraft in it stand on that very layout.</summary>
    private sealed record Oak(SimulationEngine Engine, AirportGroundLayout Layout, AiPositionConfig Ground)
    {
        public LatLon At(string a, string b) => GroundNodeOf(Layout.FindIntersectionNode(a, b), $"{a}/{b} intersection").Position;
    }

    private Oak NewOak()
    {
        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa!, 7, []);
        AircraftState parked = engine.FindAircraft(AiTestFixture.Callsign)!;
        return new Oak(engine, engine.ResolveGroundLayout(parked)!, TestAiPositions.OakGround(_zoa!));
    }

    private static AiRuleScope ScopeOf(Oak oak, params AircraftState[] world) =>
        new RuleProbe(oak.Engine, oak.Ground).Scope(world, oak.Engine.Scenario!.ElapsedSeconds);

    private static AircraftState AskerAtTS1(Oak oak) => HoldingOnTheTaxiway(oak.Engine, oak.Layout, Asker, oak.At("T", "S1"), oak.At("U", "T"));

    /// <summary>The arrival at W/B taxiing to stand 29 over U and TE.</summary>
    private static AircraftState ArrivalOverU(Oak oak)
    {
        AircraftState arrival = HoldingOnTheTaxiway(oak.Engine, oak.Layout, Arrival, oak.At("W", "B"), oak.At("U", "W"));
        Taxi(oak, arrival, "TAXI W U TE @29");
        return arrival;
    }

    private static void Taxi(Oak oak, AircraftState aircraft, string command)
    {
        CommandResult result = oak.Engine.SendCommand(aircraft.Callsign, command);
        Assert.True(result.Success, $"{aircraft.Callsign} {command}: {result.Message}");
        Assert.NotNull(aircraft.Ground.AssignedTaxiRoute);
    }

    /// <summary>The conflicts of <paramref name="asker"/>'s taxi to runway 30 over T, U and W with <paramref name="other"/>.</summary>
    private static IReadOnlyList<TaxiConflict> ConflictsOf(Oak oak, AircraftState asker, AircraftState other, double askerStartsInSeconds)
    {
        AiRuleScope scope = ScopeOf(oak, asker, other);
        TaxiRoute candidate = Resolve(scope, asker, oak.Layout, ToRunway30);
        IReadOnlyList<GroundTraffic> traffic = TaxiRouteConflicts.TrafficFor(scope, asker, oak.Layout);
        Assert.Equal(other.Callsign, Assert.Single(traffic).Aircraft.Callsign);
        return TaxiRouteConflicts.Find(oak.Layout, asker, candidate, traffic, askerStartsInSeconds);
    }

    private static TaxiRoute Resolve(AiRuleScope scope, AircraftState aircraft, AirportGroundLayout layout, string command)
    {
        TaxiCommand taxi = Assert.IsType<TaxiCommand>(Assert.Single(Assert.Single(CommandParser.ParseCompound(command).Value!.Blocks).Commands));
        TaxiRoute? route = GroundCommandHandler.ResolveTaxiRoute(aircraft, taxi, layout, TaxiInstruction.DispatchOf(scope));
        return route ?? throw new InvalidOperationException($"{aircraft.Callsign} {command} resolves to no route");
    }

    private static AirportGroundLayout SfoLayout() =>
        new TestAirportGroundData().GetLayout("SFO") ?? throw new InvalidOperationException("SFO layout missing");

    private static AircraftState AtSfo(SimulationEngine engine, AirportGroundLayout layout, string callsign, LatLon at, LatLon toward)
    {
        AircraftState aircraft = HoldingOnTheTaxiway(engine, layout, callsign, at, toward);
        aircraft.AirportId = "SFO";
        return aircraft;
    }

    private static TaxiRoute FindRoute(AirportGroundLayout layout, GroundNode from, GroundNode to)
    {
        AircraftCategory category = AircraftCategorization.Categorize("B738");
        WakeTurbulenceData.WakeClass wake = WakeTurbulenceData.WakeClassForType("B738", category);
        return TaxiPathfinder.FindRoute(layout, from.Id, to.Id, category, wake) ?? throw new InvalidOperationException($"no route to {to.Name}");
    }

    /// <summary>The T node abeam stand 15: the nearest T node its lead-in joins.</summary>
    private static GroundNode Gate15OnT(AirportGroundLayout layout)
    {
        GroundNode stand = GroundNodeOf(layout.FindParkingByName("15"), "stand 15");
        GroundNode leadIn = stand.Edges.OfType<GroundEdge>().Select(edge => edge.OtherNode(stand)).First();
        GroundNode? onT = leadIn
            .Edges.OfType<GroundEdge>()
            .Select(edge => edge.OtherNode(leadIn))
            .Where(node => (node.Id != stand.Id) && node.Edges.OfType<GroundEdge>().Any(edge => edge.MatchesTaxiway("T")))
            .MinBy(node => GeoMath.DistanceNm(node.Position, leadIn.Position));
        return GroundNodeOf(onT, "T node abeam stand 15");
    }
}
