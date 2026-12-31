using Xunit;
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
    private static (SimulationEngine Engine, AircraftState Jet, AiPositionConfig Ground) LandedAtE() => LandedAndStopped(Callsign, "B738", "E", null);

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
