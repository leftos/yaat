using Xunit;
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
/// that came off to the left at E all the same goes by B and crosses both 28s at D, never back over E.
/// </summary>
public class SfoNorthSideArrivalTests
{
    private const string Callsign = "UAL4607";

    /// <summary>How far right of both 28s a stand lies to be on the north side, in feet.</summary>
    private const double NorthSideFt = 250.0;

    private static readonly string[] The28s = ["28L", "28R"];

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
    public void AnArrivalLeftOff28LAtE_GoesByB_AndCrossesAtD(string stand)
    {
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAtE();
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
        Assert.Equal(["B", "D", "C"], TaxiRouteFormatter.CleanTaxiwaySequence(route).Take(3));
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
    /// From E off 28L no way to a north-side stand sets out behind the nose, and each that did goes by B and D; no way to another stand
    /// moves. "Before" is the first choice without the facility's list and its stretches for arrivals off a runway.
    /// </summary>
    [Fact]
    public void OffE_EveryNorthSideStandIsReachedAhead_AndNoOtherRouteMoves()
    {
        (AiRuleScope scope, AircraftState jet) = AskingOffE();
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        AirportGroundLayout before = LayoutWithoutTheStretchesOffARunway();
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

            TaxiRoute was = TaxiFlow.FirstChoice(scope, jet, before, TaxiInstruction.PreviewAuto(scope, jet, before, to), [])!;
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
            AddUnless(wrong, !turnedAbout || Words(now).StartsWith("B D ", StringComparison.Ordinal), told);
        }

        _output.WriteLine($"{north} north-side stands, {turned} of them behind the nose before; {other} other stands");
        Assert.NotEqual(0, turned);
        Assert.NotEqual(0, other);
        Assert.True(wrong.Count == 0, $"{wrong.Count} wrong of {north} north ({turned} turned) and {other} other:\n{string.Join('\n', wrong)}");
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
        TaxiRoute withoutTheList = TaxiFlow.FirstChoice(scope, jet, layout, routers, [])!;

        TaxiRoute first = TaxiFlow.FirstChoice(scope, jet, layout, routers)!;

        Assert.True(NodesOf(withoutTheList).SequenceEqual(NodesOf(first)), Moved(stand, withoutTheList, first));
    }

    /// <summary>From D right of 28L every stand is reached the way it is with neither the facility's list nor its stretches for arrivals.</summary>
    [Fact]
    public void OffDToTheRight_NoRouteMoves()
    {
        (AiRuleScope scope, AircraftState jet) = AskingOffD();
        AirportGroundLayout layout = scope.Tick.LayoutFor(jet)!;
        AirportGroundLayout before = LayoutWithoutTheStretchesOffARunway();
        List<string> wrong = [];
        List<string> byTheStretches = [];
        int north = 0;
        int other = 0;
        foreach (GroundNode stand in layout.Nodes.Values.Where(node => (node.Type == GroundNodeType.Parking) && (node.Name is not null)))
        {
            var to = TaxiDestination.ToParking(stand.Name!);
            if (TaxiInstruction.PreviewAuto(scope, jet, layout, to) is not { } routers)
            {
                continue;
            }

            TaxiRoute was = TaxiFlow.FirstChoice(scope, jet, before, TaxiInstruction.PreviewAuto(scope, jet, before, to), [])!;
            TaxiRoute now = TaxiFlow.FirstChoice(scope, jet, layout, routers)!;
            TaxiRoute withTheStretches = TaxiFlow.FirstChoice(scope, jet, layout, routers, [])!;
            north += IsOnTheNorthSide(stand) ? 1 : 0;
            other += IsOnTheNorthSide(stand) ? 0 : 1;
            AddUnless(wrong, NodesOf(was).SequenceEqual(NodesOf(now)), Moved(stand.Name!, was, now));
            AddUnless(byTheStretches, NodesOf(was).SequenceEqual(NodesOf(withTheStretches)), Moved(stand.Name!, was, withTheStretches));
        }

        string counts = $"{north} north-side stands and {other} other stands; the stretches alone move {byTheStretches.Count}";
        _output.WriteLine(counts);
        Assert.NotEqual(0, north);
        Assert.NotEqual(0, other);
        Assert.True(
            (wrong.Count == 0) && (byTheStretches.Count == 0),
            $"{wrong.Count} moved of {counts}:\n{string.Join('\n', byTheStretches)}\nin all:\n{string.Join('\n', wrong)}"
        );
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
        (SimulationEngine engine, AircraftState jet, AiPositionConfig ground) = LandedAndStopped("FDX303", "B752", "D");
        return (new RuleProbe(engine, ground).Scope([jet], engine.Scenario!.ElapsedSeconds), jet);
    }

    private static string Moved(string stand, TaxiRoute was, TaxiRoute now) =>
        $"{stand}: {Words(was)} ({was.TotalDistanceFt:F0} ft) became {Words(now)} ({now.TotalDistanceFt:F0} ft)";

    /// <summary>San Francisco's map, no other test's, with only the stretches that bind whatever runway the aircraft left.</summary>
    private static AirportGroundLayout LayoutWithoutTheStretchesOffARunway()
    {
        AirportGroundLayout layout = TestAirportGroundData.LoadUncached("SFO")!;
        List<AgainstFlowStretch> known = [.. FacilityOpsDatabase.For("SFO")!.AgainstTheFlow.Where(stretch => stretch.OffRunway is null)];
        Assert.Equal(known.Count, TaxiFlow.StretchesOf(layout, known).Count);
        return layout;
    }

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
    private static (SimulationEngine Engine, AircraftState Jet, AiPositionConfig Ground) LandedAtE() => LandedAndStopped(Callsign, "B738", "E");

    private static (SimulationEngine Engine, AircraftState Jet, AiPositionConfig Ground) LandedAndStopped(string callsign, string type, string exit)
    {
        SimulationEngine engine = ShortFinalArrival.SpawnClearedToLand("SFO", "28L", type, callsign, 4)!.Engine;
        ArtccConfigRoot zoa = TestArtccConfig.LoadZoa()!;
        engine.Scenario!.ArtccConfig = zoa;
        AircraftState jet = AiTestFixture.TickUntil(engine, callsign, IsStoppedOffTheRunway, 420);
        Assert.Equal(exit, jet.Ground.CurrentTaxiway);
        return (engine, jet, TestAiPositions.SfoGround(zoa));
    }

    private static bool IsStoppedOffTheRunway(AircraftState aircraft) =>
        (aircraft.Phases?.CurrentPhase is HoldingAfterExitPhase) && (aircraft.GroundSpeed < 0.5);
}
