using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Pilot;
using Yaat.Sim.Simulation;
using Yaat.Sim.Situation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// What judges a taxiing aircraft from outside its phase takes the line it leaves a runway by as no stop, and the same line as a stop
/// when the route comes back over it. Real KOAK: a C172 off 28R at G, sent back over 28R on G with a hold short of D between the two
/// passes, so the first stop after the way out is not the line.
/// </summary>
public sealed class ExemptExitLineJudgesTests(ITestOutputHelper output)
{
    private const string Callsign = "ARR1";
    private const int MaxSeconds = 900;
    private const int SecondsIntoExit = 15;

    /// <summary>How near (ft) its line the aircraft is judged on the way back.</summary>
    private const double NearLineFt = 200.0;

    /// <summary>The taxi speed (kts) the corner is planned under, high enough that the corner binds.</summary>
    private const double MaxCornerKts = 30.0;

    private sealed record Staged(SimulationEngine Engine, AircraftState Aircraft, AirportGroundLayout Layout, TaxiRoute Route, HoldShortPoint Line)
    {
        public RunwayInfo Runway { get; } =
            NavigationDatabase.Instance.GetRunway("OAK", "28R") ?? throw new InvalidOperationException("no runway 28R at OAK");

        public HoldShortPoint Taxiway => Route.HoldShortPoints.Single(h => h.TargetName == "D");
    }

    /// <summary>Taxiing out over 28R's line on G, not yet at it; null without the test data.</summary>
    private Staged? OnTheWayOut()
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand("OAK", "28R", "C172", Callsign, 1.0) is not { } spawned)
        {
            return null;
        }

        AircraftState aircraft = spawned.Aircraft;
        Send(spawned.Engine, "EXIT G");
        TickUntil(spawned.Engine, () => aircraft.Phases?.CurrentPhase is RunwayExitPhase);
        for (int second = 0; second < SecondsIntoExit; second++)
        {
            spawned.Engine.TickOneSecond();
        }

        Send(spawned.Engine, "TAXI C G RWY 28L");
        Send(spawned.Engine, "HS D");
        spawned.Engine.TickOneSecond();
        TaxiRoute route = Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute);
        HoldShortPoint line = Assert.Single(route.HoldShortPoints, h => h.ExemptFromNodeId is not null);
        var staged = new Staged(spawned.Engine, aircraft, aircraft.Ground.Layout!, route, line);
        Assert.IsType<TaxiingPhase>(aircraft.Phases?.CurrentPhase);
        Assert.True(route.SegmentIndexAhead(line.NodeId) < route.BindingSegmentIndexAhead(line), "already past the line");
        return staged;
    }

    /// <summary>The pilot's spoken readback of <paramref name="command"/>.</summary>
    private string ReadbackOf(Staged staged, string command)
    {
        // Pilot speech is queued for the frequency only in a solo-training room.
        staged.Engine.Scenario!.SoloTrainingMode = true;
        staged.Aircraft.PendingPilotTransmissions.Clear();
        Send(staged.Engine, command);
        PilotTransmission? readback = staged.Aircraft.PendingPilotTransmissions.FirstOrDefault(t => t.Kind == PilotTransmissionKind.Readback);
        output.WriteLine($"readback: {readback?.SpeechText}");
        return Assert.IsType<PilotTransmission>(readback).SpeechText;
    }

    /// <summary>Released from D and taxiing back toward the line, near it; null without the test data.</summary>
    private Staged? OnTheWayBack()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return null;
        }

        int taxiwaySegment = staged.Route.BindingSegmentIndexAhead(staged.Taxiway);
        Send(staged.Engine, "RES");
        TickUntil(staged.Engine, () => (staged.Route.CurrentSegmentIndex > taxiwaySegment) && (ToLineFt(staged) < NearLineFt));
        Assert.IsType<TaxiingPhase>(staged.Aircraft.Phases?.CurrentPhase);
        output.WriteLine($"on the way back, {ToLineFt(staged):F0} ft from the line");
        return staged;
    }

    private static double ToLineFt(Staged staged) =>
        GeoMath.DistanceNm(staged.Aircraft.Position, staged.Layout.Nodes[staged.Line.NodeId].Position) * GeoMath.FeetPerNm;

    private static void TickUntil(SimulationEngine engine, Func<bool> done)
    {
        for (int second = 0; (second < MaxSeconds) && !done(); second++)
        {
            engine.TickOneSecond();
        }

        Assert.True(done(), $"not reached in {MaxSeconds} s");
    }

    private void Send(SimulationEngine engine, string command)
    {
        CommandResult result = engine.SendCommand(Callsign, command);
        output.WriteLine($"{command}: success={result.Success} message={result.Message}");
        Assert.True(result.Success, $"{command} refused: {result.Message}");
    }

    private static LatLon StopOf(HoldShortPoint hold) => new(hold.Latitude!.Value, hold.Longitude!.Value);

    [Fact]
    public void RunwayOccupancy_OnTheWayOut_IsClearedPastTheLine()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        Assert.True(RunwayOccupancy.IsClearedPastTheMarking(staged.Aircraft, staged.Runway, staged.Layout));
    }

    [Fact]
    public void RunwayOccupancy_OnTheWayOut_DoesNotStopShortOfTheLine()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        Assert.False(RunwayOccupancy.IsRestrictedShortOfTheMarking(staged.Aircraft, staged.Runway, staged.Layout));
    }

    [Fact]
    public void RunwayOccupancy_OnTheWayBack_IsNotClearedPastTheLine()
    {
        if (OnTheWayBack() is not { } staged)
        {
            return;
        }

        Assert.False(RunwayOccupancy.IsClearedPastTheMarking(staged.Aircraft, staged.Runway, staged.Layout));
        staged.Line.IsCleared = true;
        Assert.True(RunwayOccupancy.IsClearedPastTheMarking(staged.Aircraft, staged.Runway, staged.Layout));
    }

    [Fact]
    public void OccupiedRunwayGoAround_OnTheWayOut_TheRouteStopsPastTheLine()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        Assert.Equal(StopOf(staged.Taxiway), OccupiedRunwayGoAround.RouteStopPose(staged.Route, staged.Runway, staged.Layout)?.Position);
    }

    [Fact]
    public void OccupiedRunwayGoAround_OnTheWayBack_TheRouteStopsAtTheLine()
    {
        if (OnTheWayBack() is not { } staged)
        {
            return;
        }

        Assert.Equal(StopOf(staged.Line), OccupiedRunwayGoAround.RouteStopPose(staged.Route, staged.Runway, staged.Layout)?.Position);
    }

    [Fact]
    public void SituationFlags_OnTheWayOut_OfferNoCrossing()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        Assert.Null(SituationFlagCalculator.NextCrossingRunway(staged.Aircraft, AircraftSituation.Taxiing, staged.Layout, ActiveRunways.Empty));
    }

    [Fact]
    public void SituationFlags_OnTheWayBack_OfferTheCrossing()
    {
        if (OnTheWayBack() is not { } staged)
        {
            return;
        }

        string? next = SituationFlagCalculator.NextCrossingRunway(staged.Aircraft, AircraftSituation.Taxiing, staged.Layout, ActiveRunways.Empty);
        Assert.True(next is "28R" or "10L", $"offers {next ?? "nothing"}");
    }

    [Fact]
    public void TaxiRouteProgress_OnTheWayOut_WalksPastTheLine()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        Assert.Null(TaxiRouteProgress.NextUnclearedCrossing(staged.Aircraft, staged.Layout));
    }

    [Fact]
    public void TaxiRouteProgress_OnTheWayBack_StopsAtTheLine()
    {
        if (OnTheWayBack() is not { } staged)
        {
            return;
        }

        PendingHoldShort? pending = TaxiRouteProgress.NextUnclearedCrossing(staged.Aircraft, staged.Layout);
        Assert.Same(staged.Line, pending?.Point);
        Assert.InRange(pending!.DistanceFt, 0.0, 2.0 * NearLineFt);
    }

    [Fact]
    public void BareRes_OnTheWayOut_ReadsTheContinuationToTheNextStop()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        string readback = ReadbackOf(staged, "RES");

        Assert.Contains("continue taxi", readback);
        Assert.Contains("hold short of runway two eight right", readback);
    }

    /// <summary>
    /// The TAXI in this block stops first at D, before the route gets back to 28R's line, so the CROSS of 28R is not read by the
    /// route and keeps its own clause.
    /// </summary>
    [Fact]
    public void TaxiHoldShortAndCross_FirstStopBetweenThePasses_KeepsTheCrossClause()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        string readback = ReadbackOf(staged, "TAXI C G RWY 28L, HS D, CROSS 28R");

        Assert.Contains("cross runway two eight right", readback);
    }

    /// <summary>
    /// The first stop the TAXI readback reads is the line on the way back, not on the way out, so a bar between the two passes is
    /// read with the route and its CROSS adds nothing. The route crosses no other runway there, so the bar is put in by hand.
    /// </summary>
    [Fact]
    public void CrossOfABarBetweenThePasses_IsCoveredByTheRouteReadback()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        List<TaxiRouteSegment> segments = staged.Route.Segments;
        int exit = segments.FindIndex(s => s.ToNodeId == staged.Line.NodeId);
        int entry = segments.FindLastIndex(s => s.ToNodeId == staged.Line.NodeId);
        var between = new HoldShortPoint
        {
            NodeId = segments[(exit + entry) / 2].ToNodeId,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = "15/33",
            IsCleared = true,
        };
        var route = new TaxiRoute { Segments = segments, HoldShortPoints = [staged.Line, between] };
        Assert.False(staged.Line.IsCleared);
        Assert.NotEqual(staged.Line.NodeId, between.NodeId);

        Assert.True(GroundCommandHandler.IsCoveredByRouteReadback(new CrossRunwayCommand(["33"], [], false), route, []));
    }

    /// <summary>
    /// The speed planned for a sharp corner at a line passed on the way out is the one planned at a cleared line: both are hold
    /// points, which the aircraft reaches exactly, so neither corner is rounded from short of the node.
    /// </summary>
    [Fact]
    public void ExemptLine_CornerSpeedIsThatOfAClearedOne()
    {
        if (OnTheWayOut() is not { } staged)
        {
            return;
        }

        (TaxiRouteSegment before, TaxiRouteSegment into, TaxiRouteSegment outOf) = SharpStraightCorner(staged.Layout);
        double cleared = SpeedShortOfTheCorner(staged, [before, into, outOf], exempt: false);
        double exempt = SpeedShortOfTheCorner(staged, [before, into, outOf], exempt: true);

        Assert.True(cleared < MaxCornerKts, "the corner does not bind the speed");
        Assert.Equal(cleared, exempt, 6);
    }

    /// <summary>The speed asked for near the end of the first of <paramref name="segments"/>, a hold short ending the second.</summary>
    private static double SpeedShortOfTheCorner(Staged staged, List<TaxiRouteSegment> segments, bool exempt)
    {
        var line = new HoldShortPoint
        {
            NodeId = segments[1].ToNodeId,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = "28R/10L",
            ExemptFromNodeId = exempt ? segments[1].FromNodeId : null,
            IsCleared = !exempt,
        };
        var route = new TaxiRoute { Segments = segments, HoldShortPoints = [line] };
        DirectionalEdge first = segments[0].Edge;
        var heading = new TrueHeading(first.ArrivalBearing);
        const double shortFt = 10.0;
        staged.Aircraft.Position = GeoMath.ProjectPoint(first.ToNode.Position, heading.ToReciprocal(), shortFt / GeoMath.FeetPerNm);
        staged.Aircraft.TrueHeading = heading;
        staged.Aircraft.IndicatedAirspeed = 10.0;
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = staged.Aircraft,
            Targets = staged.Aircraft.Targets,
            Category = AircraftCategory.Piston,
            DeltaSeconds = 0.25,
            Runway = null,
            FieldElevation = 0,
            GroundLayout = staged.Layout,
            Logger = NullLogger.Instance,
        };
        var navigator = new GroundNavigator { MaxSpeedKts = MaxCornerKts };
        navigator.SetupSegment(route, ctx, _ => true);
        navigator.Tick(ctx, isLastSegment: false, _ => true);
        return Assert.NotNull(navigator.RequestedSpeedKts);
    }

    /// <summary>Three straight edges in a row: a long one, a short one in line with it, and a sharp corner off that.</summary>
    private static (TaxiRouteSegment Before, TaxiRouteSegment Into, TaxiRouteSegment OutOf) SharpStraightCorner(AirportGroundLayout layout)
    {
        foreach (GroundNode corner in layout.Nodes.Values.OrderBy(n => n.Id))
        {
            foreach (TaxiRouteSegment into in StraightsFrom(corner).Select(s => Reversed(s)))
            {
                TaxiRouteSegment? outOf = StraightsFrom(corner).FirstOrDefault(s => TurnDeg(into, s) is > 60.0 and < 120.0);
                TaxiRouteSegment? before = StraightsFrom(into.Edge.FromNode)
                    .Select(s => Reversed(s))
                    .FirstOrDefault(s => (TurnDeg(s, into) < 10.0) && (LengthFt(s) > 50.0));
                if ((LengthFt(into) is > 20.0 and < 150.0) && (outOf is not null) && (before is not null) && (LengthFt(outOf) > 50.0))
                {
                    return (before, into, outOf);
                }
            }
        }

        throw new InvalidOperationException("no sharp straight corner at OAK");
    }

    private static IEnumerable<TaxiRouteSegment> StraightsFrom(GroundNode node) =>
        node
            .Edges.OfType<GroundEdge>()
            .Where(e => !e.IsRunwayCenterline && !e.IsRamp)
            .Select(e => new TaxiRouteSegment { Edge = e.Directed(node, e.OtherNode(node)), TaxiwayName = e.TaxiwayName });

    private static TaxiRouteSegment Reversed(TaxiRouteSegment segment) =>
        new() { Edge = segment.Edge.Edge.Directed(segment.Edge.ToNode, segment.Edge.FromNode), TaxiwayName = segment.TaxiwayName };

    private static double TurnDeg(TaxiRouteSegment into, TaxiRouteSegment outOf) =>
        GeoMath.AbsBearingDifference(into.Edge.ArrivalBearing, outOf.Edge.DepartureBearing);

    private static double LengthFt(TaxiRouteSegment segment) => segment.Edge.DistanceNm * GeoMath.FeetPerNm;
}
