using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// The distance a taxi stops on at a bar (<see cref="TaxiingPhase.PaintAwareDistanceToHoldShortFt"/>) and the arrival verdict a
/// hold is taken with (<see cref="TaxiingPhase.ArrivalAt(AirportGroundLayout?, TaxiRoute, AircraftState, HoldShortPoint)"/>), on
/// the real OAK layout. At a runway bar the stop reads the nose against the holding position marking as well as the gear along
/// the route, so an aircraft off its leg and turned off its heading stops with the nose behind the paint (AIM 2-3-5.a.1); a
/// taxiway bar keeps the along-route distance.
/// </summary>
public class PaintAwareHoldShortDistanceTests
{
    private const string Callsign = "N7LJ";
    private const string Type = "LJ45";

    /// <summary>How far (ft) off its leg the gear is staged, as N7LJ took its 28R hold on B.</summary>
    private const double OffLegFt = 25.0;

    /// <summary>How far (deg) the heading is turned off the leg's, as N7LJ's was.</summary>
    private const double SkewDeg = 18.0;

    /// <summary>Agreement (ft) between the paint and the along-route measure for an aircraft on its leg and aligned with it.</summary>
    private const double OnLegAgreementFt = 0.5;

    /// <summary>Ground speed (kts) the rolling aircraft is staged at, slow enough to stop within a few feet.</summary>
    private const double RollingKts = 8.0;

    /// <summary>Ground speed (kts) below which the rolling aircraft counts as at rest.</summary>
    private const double RollingStoppedKts = 0.01;

    /// <summary>Simulated seconds the rolling aircraft may take to come to rest (hang guard).</summary>
    private const int RestBudgetSeconds = 60;

    public PaintAwareHoldShortDistanceTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void RunwayBar_OnTheLegAligned_StopIsTheAlongRouteStop()
    {
        Staged s = StageAt28RBarOnB();
        Pose(s, backFt: 20.0, lateralFt: 0.0, skewDeg: 0.0);

        double alongFt = TaxiingPhase.AlongRouteDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft.Position, s.Bar);
        double paintFt = TaxiingPhase.PaintAwareDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft, s.Bar);

        Assert.True(
            Math.Abs(paintFt - alongFt) <= OnLegAgreementFt,
            $"on the leg: paint-aware {paintFt:F2} ft, along-route {alongFt:F2} ft, nose {NoseDepthFt(s):F2} ft past the marking"
        );
    }

    [Fact]
    public void RunwayBar_OffTheLegTurned18Deg_NoseBeyondTheTolerance_StopIsBehindTheNose()
    {
        Staged s = StageAt28RBarOnB();
        Pose(s, backFt: -8.0, lateralFt: OffLegFt, skewDeg: SkewDeg);

        double alongFt = TaxiingPhase.AlongRouteDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft.Position, s.Bar);
        double noseDepthFt = NoseDepthFt(s);
        Assert.True(alongFt > 0.0, $"staging: the along-route measure reads {alongFt:F2} ft, not the stop still ahead");
        Assert.True(noseDepthFt > RunwayOccupancy.HoldLineFoulToleranceFt, $"staging: the nose is only {noseDepthFt:F2} ft past the marking");

        double paintFt = TaxiingPhase.PaintAwareDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft, s.Bar);
        Assert.Equal(-noseDepthFt, paintFt, 3);
    }

    /// <summary>
    /// A rolling aircraft found with its nose already past the tolerance stops where it is: the nose reading still governs, so its
    /// stop lies behind it and it brakes firm rather than rolling on to the along-route stop, and the hold taken there reports it
    /// past the line.
    /// </summary>
    [Fact]
    public void RunwayBar_NoseAlreadyPastTheToleranceWhileRolling_StopsShortOfTheAlongRouteStop()
    {
        Staged s = StageAt28RBarOnB();
        Pose(s, backFt: -8.0, lateralFt: OffLegFt, skewDeg: SkewDeg);
        double noseDepthFt = NoseDepthFt(s);
        Assert.True(noseDepthFt > RunwayOccupancy.HoldLineFoulToleranceFt, $"staging: the nose is only {noseDepthFt:F2} ft past the marking");
        double alongFt = TaxiingPhase.AlongRouteDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft.Position, s.Bar);
        Assert.True(alongFt > 0.0, $"staging: the along-route measure reads {alongFt:F2} ft, not the stop still ahead");
        Assert.True(
            TaxiingPhase.PaintAwareDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft, s.Bar) < 0.0,
            "staging: the stop the paint reads is not behind the nose"
        );

        // The fixture's TAXI started the phase at the spawn, before the aircraft was staged on the bar's segment: start the taxi
        // again on the staged pose, as the re-route that carries an aircraft into a bar it must hold short of does.
        TaxiingPhase phase = Assert.IsType<TaxiingPhase>(s.Aircraft.Phases?.CurrentPhase);
        phase.OnStart(CommandDispatcher.BuildMinimalContext(s.Aircraft, ActiveRunways.Empty, s.Layout));

        s.Aircraft.IndicatedAirspeed = RollingKts;
        int seconds = 0;
        while ((seconds < RestBudgetSeconds) && (s.Aircraft.GroundSpeed >= RollingStoppedKts))
        {
            s.Engine.TickOneSecond();
            seconds++;
        }
        Assert.True(
            s.Aircraft.GroundSpeed < RollingStoppedKts,
            $"{Callsign} is still rolling at {s.Aircraft.GroundSpeed:F2} kt after {RestBudgetSeconds} s"
        );

        double restAlongFt = TaxiingPhase.AlongRouteDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft.Position, s.Bar);
        Assert.True(
            restAlongFt > 0.0,
            $"{Callsign} came to rest {restAlongFt:F2} ft along the route to the stop: it rolled on to the along-route stop"
        );
        HoldingShortPhase hold = Assert.IsType<HoldingShortPhase>(s.Aircraft.Phases?.CurrentPhase);
        Assert.Equal(s.Bar.NodeId, hold.HoldShort.NodeId);
        Assert.Equal(HoldShortArrival.BeyondWithoutUnableCall, hold.Arrival);
    }

    [Fact]
    public void RunwayBar_OffTheLegTurned18Deg_NoseShortOfTheMarking_StopsTheNoseAtTheMarking()
    {
        Staged s = StageAt28RBarOnB();
        Pose(s, backFt: 20.0, lateralFt: OffLegFt, skewDeg: SkewDeg);

        double alongFt = TaxiingPhase.AlongRouteDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft.Position, s.Bar);
        double noseDepthFt = NoseDepthFt(s);
        Assert.True(-noseDepthFt < alongFt, $"staging: the nose is {-noseDepthFt:F2} ft short of the marking, along-route {alongFt:F2} ft");

        double paintFt = TaxiingPhase.PaintAwareDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft, s.Bar);
        Assert.Equal(-noseDepthFt, paintFt, 3);
    }

    [Fact]
    public void RunwayBar_StoppedOffTheLeg_NosePastTheTolerance_ArrivesBeyond()
    {
        Staged s = StageAt28RBarOnB();
        Pose(s, backFt: -8.0, lateralFt: OffLegFt, skewDeg: SkewDeg);
        Assert.True(NoseDepthFt(s) > RunwayOccupancy.HoldLineFoulToleranceFt, $"staging: the nose is only {NoseDepthFt(s):F2} ft past");

        Assert.Equal(HoldShortArrival.BeyondWithoutUnableCall, TaxiingPhase.ArrivalAt(s.Layout, s.Route, s.Aircraft, s.Bar));
    }

    [Fact]
    public void RunwayBar_StoppedOnTheLegAtTheStop_ArrivesHeldShort()
    {
        Staged s = StageAt28RBarOnB();
        Pose(s, backFt: GroundNavigator.SetBackStopMarginFt, lateralFt: 0.0, skewDeg: 0.0);

        Assert.Equal(HoldShortArrival.HeldShort, TaxiingPhase.ArrivalAt(s.Layout, s.Route, s.Aircraft, s.Bar));
    }

    [Fact]
    public void RunwayBar_OffTheLegOnAnEarlierSegment_StopIsTheAlongRouteStop()
    {
        Staged s = StageAt28RBarOnB();
        Assert.True(s.BarSegmentIndex > 0, "staging: the bar's segment is the route's first");
        int earlier = s.BarSegmentIndex - 1;
        DirectionalEdge leg = s.Route.Segments[earlier].Edge;
        LatLon onLeg = GeoMath.ProjectPoint(leg.ToNode.Position, new TrueHeading(Normalize(leg.ArrivalBearing + 180.0)), 20.0 / GeoMath.FeetPerNm);
        s.Aircraft.Position = GeoMath.ProjectPoint(onLeg, new TrueHeading(Normalize(leg.ArrivalBearing + 90.0)), OffLegFt / GeoMath.FeetPerNm);
        s.Aircraft.TrueHeading = new TrueHeading(Normalize(leg.ArrivalBearing + SkewDeg));
        s.Route.CurrentSegmentIndex = earlier;

        double alongFt = TaxiingPhase.AlongRouteDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft.Position, s.Bar);
        double noseDepthFt =
            TaxiingPhase.NoseDepthPastRunwayMarkingFt(s.Layout, s.Aircraft, s.Bar)
            ?? throw new InvalidOperationException(
                "staging: the nose reading is unavailable, so the along-route stop is not explained by the segment guard"
            );
        Assert.True(
            -noseDepthFt < alongFt,
            $"staging: nose {-noseDepthFt:F2} ft from the marking, along-route {alongFt:F2} ft: the segment guard does not explain the stop"
        );
        double paintFt = TaxiingPhase.PaintAwareDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft, s.Bar);

        Assert.Equal(alongFt, paintFt);
    }

    [Fact]
    public void TaxiwayBar_OffTheLegTurned18Deg_StopIsTheAlongRouteStop()
    {
        Staged s = StageAtTaxiwayBarT();
        Pose(s, backFt: -8.0, lateralFt: OffLegFt, skewDeg: SkewDeg);

        double alongFt = TaxiingPhase.AlongRouteDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft.Position, s.Bar);
        double paintFt = TaxiingPhase.PaintAwareDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft, s.Bar);

        Assert.Equal(alongFt, paintFt);
        bool beyondAlongTheRoute = TaxiingPhase.PastHoldShortPointFt(s.Layout, s.Route, s.Aircraft.Position, s.Bar) > TaxiingPhase.SetBackStopTakeFt;
        HoldShortArrival alongTheRoute = beyondAlongTheRoute ? HoldShortArrival.BeyondWithoutUnableCall : HoldShortArrival.HeldShort;
        Assert.Equal(alongTheRoute, TaxiingPhase.ArrivalAt(s.Layout, s.Route, s.Aircraft, s.Bar));
    }

    [Fact]
    public void RunwayBar_ApproachedFromTheRunwaySide_StopIsTheAlongRouteStop()
    {
        Staged s = StageAt33BarOnCFromTheRunwaySide();
        Pose(s, backFt: 106.5, lateralFt: 0.0, skewDeg: 0.0);
        double alongFt = TaxiingPhase.AlongRouteDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft.Position, s.Bar);
        Assert.True(alongFt > 100.0, $"staging: the stop is only {alongFt:F2} ft ahead along the route");
        double noseDepthFt = NoseDepthFt(s, "33");
        Assert.True(
            -noseDepthFt < alongFt,
            $"staging: nose {-noseDepthFt:F2} ft from the 33 marking, along-route {alongFt:F2} ft: the gear-side guard does not explain the stop"
        );
        double paintFt = TaxiingPhase.PaintAwareDistanceToHoldShortFt(s.Layout, s.Route, s.Aircraft, s.Bar);
        Assert.Equal(alongFt, paintFt, 3);
    }

    [Fact]
    public void RunwayBar_ApproachedFromTheRunwaySide_AtRestShortOfTheStop_ArrivesHeldShort()
    {
        Staged s = StageAt33BarOnCFromTheRunwaySide();
        Pose(s, backFt: 8.0, lateralFt: 0.0, skewDeg: 0.0);
        Assert.Equal(HoldShortArrival.HeldShort, TaxiingPhase.ArrivalAt(s.Layout, s.Route, s.Aircraft, s.Bar));
    }

    /// <summary>A C172 on KOAK C from node 1130 toward the 33 bar (353), which it reaches from the runway side, HS 33 at rest.</summary>
    private static Staged StageAt33BarOnCFromTheRunwaySide()
    {
        (SimulationEngine engine, AirportGroundLayout layout) = BuildOak();
        GroundNode bar = TestLayoutNodes.RunwayHoldShortOnTaxiway(layout, "33", "C") ?? throw new InvalidOperationException("no 33 bar on C");
        List<GroundEdge> edges = [.. bar.Edges.OfType<GroundEdge>().Where(e => e.MatchesTaxiway("C")).OrderByDescending(e => e.DistanceNm)];
        GroundNode behind = edges[0].OtherNode(bar);
        GroundNode past = edges[^1].OtherNode(bar);
        RunwayInfo runway = NavigationDatabase.Instance.GetRunway("OAK", "33") ?? throw new InvalidOperationException("no OAK 33");
        Assert.True(
            RunwayHoldBars.CentrelineFt(runway, behind.Position) < RunwayHoldBars.CentrelineFt(runway, bar.Position),
            "staging: the approach does not come from the runway side of the bar"
        );
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            new SfoGround(engine, layout),
            "N401YA",
            "C172",
            (behind, new TrueHeading(GeoMath.BearingTo(behind.Position, bar.Position))),
            new HoldingInPositionPhase()
        );
        Assert.True(engine.SendCommand("N401YA", $"TAXI #{behind.Id} #{past.Id}").Success);
        Assert.True(engine.SendCommand("N401YA", "HS 33").Success);
        return StageOnRoute(layout, engine, aircraft, bar.Id);
    }

    /// <summary>
    /// An aircraft with its route, the bar it holds short of, the index of the segment that ends at the bar, and the engine it moves
    /// under.
    /// </summary>
    private sealed record Staged(
        AirportGroundLayout Layout,
        AircraftState Aircraft,
        TaxiRoute Route,
        HoldShortPoint Bar,
        int BarSegmentIndex,
        SimulationEngine Engine
    );

    /// <summary>
    /// N7LJ on B north of 28R, routed across it (<c>TAXI B RWY 28L</c>), so the route carries the north 28R bar on B uncleared.
    /// </summary>
    private static Staged StageAt28RBarOnB()
    {
        (SimulationEngine engine, AirportGroundLayout layout) = BuildOak();
        GroundNode[] bars =
        [
            .. layout.Nodes.Values.Where(n =>
                (n.Type == GroundNodeType.RunwayHoldShort) && (n.RunwayId is { } id) && id.Contains("28R") && n.Edges.Any(e => e.MatchesTaxiway("B"))
            ),
        ];
        GroundNode south = layout.FindIntersectionNode("V", "B") ?? throw new InvalidOperationException("OAK has no V/B junction");
        GroundNode north = bars.MaxBy(n => GeoMath.DistanceNm(n.Position, south.Position)) ?? throw new InvalidOperationException("no 28R bar on B");
        (GroundNode start, GroundNode toward) = WalkAwayAlongB(north, south, minFt: 400.0);
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            new SfoGround(engine, layout),
            Callsign,
            Type,
            (start, new TrueHeading(GeoMath.BearingTo(start.Position, toward.Position))),
            new HoldingInPositionPhase()
        );
        Assert.True(engine.SendCommand(Callsign, "TAXI B RWY 28L").Success);
        return StageOnRoute(layout, engine, aircraft, north.Id);
    }

    /// <summary>A B738 at Spot E on TE, routed <c>TAXI TE T U HS T</c>, so the route carries the taxiway bar of T.</summary>
    private static Staged StageAtTaxiwayBarT()
    {
        (SimulationEngine engine, AirportGroundLayout layout) = BuildOak();
        GroundNode spot = layout.FindSpotNodeByName("E") ?? throw new InvalidOperationException("OAK has no spot E");
        GroundNode junction = layout.FindIntersectionNode("TE", "T") ?? throw new InvalidOperationException("OAK has no TE/T");
        GroundNode toward =
            spot.Edges.Select(e => e.OtherNode(spot)).MinBy(n => GeoMath.DistanceNm(n.Position, junction.Position))
            ?? throw new InvalidOperationException($"spot E has no edge toward {junction.Id}");
        AircraftState aircraft = SfoGroundHarness.SpawnAt(
            new SfoGround(engine, layout),
            Callsign,
            "B738",
            (spot, new TrueHeading(GeoMath.BearingTo(spot.Position, toward.Position))),
            new HoldingInPositionPhase()
        );
        Assert.True(engine.SendCommand(Callsign, "TAXI TE T U HS T").Success);
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute ?? throw new InvalidOperationException("no route");
        HoldShortPoint bar = route.HoldShortPoints.First(h => h.TargetName == "T");
        Assert.NotEqual(GroundNodeType.RunwayHoldShort, layout.Nodes[bar.NodeId].Type);
        return StageOnRoute(layout, engine, aircraft, bar.NodeId);
    }

    private static Staged StageOnRoute(AirportGroundLayout layout, SimulationEngine engine, AircraftState aircraft, int barNodeId)
    {
        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute ?? throw new InvalidOperationException($"{aircraft.Callsign} has no taxi route");
        int index = route.Segments.FindIndex(seg => seg.ToNodeId == barNodeId);
        Assert.True(index >= 0, $"the route {route.ToSummary()} does not reach bar #{barNodeId}");
        HoldShortPoint bar = route.GetHoldShortAt(barNodeId) ?? throw new InvalidOperationException($"no hold short at #{barNodeId}");
        Assert.False(bar.IsCleared);
        Assert.NotNull(bar.Latitude);
        route.CurrentSegmentIndex = index;
        return new Staged(layout, aircraft, route, bar, index, engine);
    }

    /// <summary>
    /// Puts the gear <paramref name="backFt"/> short of the bar's stop along the leg into the bar (past it when negative),
    /// <paramref name="lateralFt"/> right of the leg, the heading <paramref name="skewDeg"/> right of the leg's, at rest.
    /// </summary>
    private static void Pose(Staged s, double backFt, double lateralFt, double skewDeg)
    {
        double legDeg = s.Route.Segments[s.BarSegmentIndex].Edge.ArrivalBearing;
        var stop = new LatLon(
            s.Bar.Latitude ?? throw new InvalidOperationException($"bar #{s.Bar.NodeId} has no latitude"),
            s.Bar.Longitude ?? throw new InvalidOperationException($"bar #{s.Bar.NodeId} has no longitude")
        );
        LatLon onLeg = GeoMath.ProjectPoint(stop, new TrueHeading(Normalize(legDeg + 180.0)), backFt / GeoMath.FeetPerNm);
        s.Aircraft.Position = GeoMath.ProjectPoint(onLeg, new TrueHeading(Normalize(legDeg + 90.0)), lateralFt / GeoMath.FeetPerNm);
        s.Aircraft.TrueHeading = new TrueHeading(Normalize(legDeg + skewDeg));
        s.Aircraft.IndicatedAirspeed = 0;
    }

    private static double NoseDepthFt(Staged s) => NoseDepthFt(s, "28R");

    private static double NoseDepthFt(Staged s, string runwayId)
    {
        RunwayInfo runway =
            NavigationDatabase.Instance.GetRunway("OAK", runwayId) ?? throw new InvalidOperationException($"no OAK {runwayId} in navdata");
        LatLon nose = AircraftBody.Of(s.Aircraft.AircraftType).PointOf(AircraftBodyPart.Nose, s.Aircraft.Position, s.Aircraft.TrueHeading.Degrees);
        return RunwayHoldBars.DepthPastMarkingFt(s.Layout, runway, s.Layout.Nodes[s.Bar.NodeId], nose, s.Aircraft.Position);
    }

    /// <summary>Walks B from <paramref name="bar"/> away from <paramref name="other"/> until at least <paramref name="minFt"/> out.</summary>
    private static (GroundNode Start, GroundNode Toward) WalkAwayAlongB(GroundNode bar, GroundNode other, double minFt)
    {
        GroundNode previous = bar;
        GroundNode current = bar;
        while (GeoMath.DistanceNm(current.Position, bar.Position) * GeoMath.FeetPerNm < minFt)
        {
            GroundNode? next = current
                .Edges.Where(e => e.MatchesTaxiway("B"))
                .Select(e => e.OtherNode(current))
                .Where(n => n.Id != previous.Id)
                .MaxBy(n => GeoMath.DistanceNm(n.Position, other.Position));
            if (next is null)
            {
                break;
            }

            previous = current;
            current = next;
        }

        Assert.True(current.Id != bar.Id, $"B goes nowhere from bar #{bar.Id}");
        return (current, previous);
    }

    private static (SimulationEngine Engine, AirportGroundLayout Layout) BuildOak()
    {
        var groundData = new TestAirportGroundData();
        AirportGroundLayout layout = groundData.GetLayout("OAK") ?? throw new InvalidOperationException("no OAK layout");
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped())
        {
            Scenario = new SimScenarioState
            {
                ScenarioId = "yaat-3555",
                ScenarioName = "YAAT-3555 paint-aware hold short",
                RngSeed = 42,
                OriginalScenarioJson = "{}",
                PrimaryAirportId = "OAK",
                AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
            },
        };
        return (engine, layout);
    }

    private static double Normalize(double deg) => ((deg % 360.0) + 360.0) % 360.0;
}
