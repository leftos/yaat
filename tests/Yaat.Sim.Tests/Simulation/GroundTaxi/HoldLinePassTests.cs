using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Which pass of a runway hold line a taxi route holds at, on real KOAK: a C172 leaving 28R at G and sent back over 28R on G meets
/// G's line twice, first leaving the runway and then coming back to cross it.
/// </summary>
public sealed partial class HoldLinePassTests(ITestOutputHelper output)
{
    private const string Callsign = "ARR1";
    private const string Type = "C172";
    private const int MaxSeconds = 900;

    private sealed record Staged(SimulationEngine Engine, AircraftState Aircraft, AirportGroundLayout Layout, TaxiRoute Route);

    /// <summary>The route <paramref name="taxi"/> gives the arrival as it turns off 28R at G; null without the test data.</summary>
    private Staged? RouteWhileExitingAtG(string taxi)
    {
        SimLogBuilder.CreateForTest(output).InitializeSimLog();
        if (ShortFinalArrival.SpawnClearedToLand("OAK", "28R", Type, Callsign, 1.0) is not { } spawned)
        {
            return null;
        }

        Send(spawned.Engine, "EXIT G");
        AircraftState aircraft = spawned.Aircraft;
        for (int second = 0; (second < MaxSeconds) && (aircraft.Phases?.CurrentPhase is not RunwayExitPhase); second++)
        {
            spawned.Engine.TickOneSecond();
        }

        Assert.IsType<RunwayExitPhase>(aircraft.Phases?.CurrentPhase);
        Send(spawned.Engine, taxi);
        var staged = new Staged(spawned.Engine, aircraft, aircraft.Ground.Layout!, Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute));
        Print(staged);
        return staged;
    }

    private void Send(SimulationEngine engine, string command)
    {
        CommandResult result = engine.SendCommand(Callsign, command);
        output.WriteLine($"{command}: success={result.Success} message={result.Message}");
        Assert.True(result.Success, $"{command} refused: {result.Message}");
    }

    private void Print(Staged staged)
    {
        IEnumerable<string> legs = staged.Route.Segments.Select(s => $"{s.FromNodeId}>{s.ToNodeId}({s.Edge.DistanceNm * GeoMath.FeetPerNm:F0})");
        output.WriteLine($"nodes {string.Join(" ", legs)}");
        foreach (RouteRunwayBar row in RouteRunwayBars.Of(staged.Layout, staged.Route.Segments))
        {
            output.WriteLine($"bar #{row.NodeId} {row.RunwayId} {row.Role} at segment {row.SegmentIndex}");
        }

        foreach (HoldShortPoint hold in staged.Route.HoldShortPoints)
        {
            output.WriteLine($"hold #{hold.NodeId} {hold.Reason} {hold.TargetName} exempt from {hold.ExemptFromNodeId} stop {Stop(hold)}");
        }
    }

    private static LatLon Stop(HoldShortPoint hold) => new(hold.Latitude!.Value, hold.Longitude!.Value);

    private static double Ft(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    /// <summary>The hold at G's line of 28R that the route passes twice, and the segments that end there.</summary>
    private static (HoldShortPoint Hold, int ExitSegment, int EntrySegment) TwicePassed(Staged staged)
    {
        List<int> barsOnG = [.. TestLayoutNodes.RunwayHoldShortsOnTaxiway(staged.Layout, "28R", "G").Select(n => n.Id)];
        List<TaxiRouteSegment> segments = staged.Route.Segments;
        HoldShortPoint hold = Assert.Single(
            staged.Route.HoldShortPoints,
            h => barsOnG.Contains(h.NodeId) && (segments.Count(s => s.ToNodeId == h.NodeId) == 2)
        );
        return (hold, segments.FindIndex(s => s.ToNodeId == hold.NodeId), segments.FindLastIndex(s => s.ToNodeId == hold.NodeId));
    }

    [Fact]
    public void BackOverTheExitLine_StampsTheExitPass()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint hold, int exit, _) = TwicePassed(staged);

        Assert.Equal(staged.Route.Segments[exit].FromNodeId, hold.ExemptFromNodeId);
    }

    [Fact]
    public void BackOverTheExitLine_HoldsOnlyOnTheLaterPass()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint hold, int exit, int entry) = TwicePassed(staged);

        Assert.Null(staged.Route.HoldAtSegmentEnd(exit));
        Assert.Same(hold, staged.Route.HoldAtSegmentEnd(entry));
        Assert.Equal(entry, staged.Route.BindingSegmentIndexAhead(hold));
        Assert.Same(hold, staged.Route.HoldAhead(hold.NodeId));
        Assert.Same(hold, staged.Route.HoldOfNode(hold.NodeId));
    }

    /// <summary>A cut at the line ends where the line holds, on the way back, and still goes out over it freely.</summary>
    [Fact]
    public void CutAtTheLine_EndsAtTheLaterPass()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint hold, int exit, int entry) = TwicePassed(staged);

        TaxiRoute cut = staged.Route.TruncateAt(hold.NodeId);

        Assert.Equal(entry + 1, cut.Segments.Count);
        Assert.Null(cut.HoldAtSegmentEnd(exit));
        Assert.Same(hold, cut.HoldAtSegmentEnd(entry));
    }

    [Fact]
    public void BackOverTheExitLine_StopIsOnTheSideTheLaterPassComesFrom()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint hold, int exit, int entry) = TwicePassed(staged);
        LatLon runwaySide = staged.Route.Segments[exit].Edge.FromNode.Position;
        LatLon bar = staged.Layout.Nodes[hold.NodeId].Position;
        double halfLengthFt = AircraftLength.ResolveFt(Type) / 2.0;
        // The node next to the line can lie nearer to it than the stop does, so the side is read from one farther back.
        LatLon entrySide = staged.Route.Segments.Take(entry + 1).Select(s => s.Edge.FromNode.Position).Last(p => Ft(p, bar) > 2.0 * halfLengthFt);

        Assert.True(Ft(Stop(hold), entrySide) < Ft(bar, entrySide), "the stop is not short of the line on the entry side");
        Assert.True(Ft(Stop(hold), runwaySide) > Ft(bar, runwaySide), "the stop is on the runway side of the line");
        Assert.Equal(halfLengthFt, Ft(Stop(hold), bar), 0.5);
    }

    [Fact]
    public void ExitPass_SurvivesASnapshotRoundTrip()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint hold, int exit, _) = TwicePassed(staged);
        string json = JsonSerializer.Serialize(staged.Route.ToSnapshot());

        TaxiRoute restored = Assert.IsType<TaxiRoute>(TaxiRoute.FromSnapshot(JsonSerializer.Deserialize<TaxiRouteDto>(json)!, staged.Layout));

        Assert.Equal(staged.Route.Segments[exit].FromNodeId, restored.HoldOfNode(hold.NodeId)?.ExemptFromNodeId);
    }

    [Fact]
    public void EachLinePassedOnce_StampsNothingAndKeepsTheStops()
    {
        if (RouteWhileExitingAtG("TAXI C B RWY 28L") is not { } staged)
        {
            return;
        }

        TaxiRoute route = staged.Route;
        List<HoldShortPoint> bars = [.. route.HoldShortPoints.Where(h => staged.Layout.Nodes[h.NodeId].Type == GroundNodeType.RunwayHoldShort)];
        Assert.NotEmpty(bars);
        Assert.All(route.HoldShortPoints, h => Assert.Null(h.ExemptFromNodeId));
        double halfLengthFt = AircraftLength.ResolveFt(Type) / 2.0;
        Assert.All(
            bars,
            h =>
            {
                TaxiRouteSegment arrival = Assert.Single(route.Segments, s => s.ToNodeId == h.NodeId);
                LatLon bar = arrival.Edge.ToNode.Position;
                Assert.Equal(halfLengthFt, Ft(Stop(h), bar), 0.5);
                LatLon from = arrival.Edge.FromNode.Position;
                Assert.True(Ft(Stop(h), from) < Ft(bar, from), $"#{h.NodeId} stops past its line");
            }
        );
    }

    /// <summary>
    /// A route over <paramref name="segments"/> with one uncleared hold, at <paramref name="nodeId"/>, its exit pass stamped as a
    /// route being built has it.
    /// </summary>
    private static (TaxiRoute Route, HoldShortPoint Hold) Stamped(
        Staged staged,
        IEnumerable<TaxiRouteSegment> segments,
        int nodeId,
        HoldShortReason reason
    )
    {
        var hold = new HoldShortPoint
        {
            NodeId = nodeId,
            Reason = reason,
            TargetName = "28R/10L",
        };
        var route = new TaxiRoute { Segments = [.. segments], HoldShortPoints = [hold] };
        route.StampExitPasses(staged.Layout);
        return (route, hold);
    }

    private static TaxiRouteSegment Reversed(TaxiRouteSegment segment) =>
        new() { Edge = segment.Edge.Edge.Directed(segment.Edge.ToNode, segment.Edge.FromNode), TaxiwayName = segment.TaxiwayName };

    private static IEnumerable<RunwayBarRole> RolesAt(Staged staged, TaxiRoute route, int nodeId) =>
        RouteRunwayBars.Of(staged.Layout, route.Segments).Where(row => row.NodeId == nodeId).Select(row => row.Role);

    [Fact]
    public void HoldAtStart_RouteStartsByLeavingOverTheLine_IsNull()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint line, int exit, int entry) = TwicePassed(staged);
        (TaxiRoute route, HoldShortPoint hold) = Stamped(staged, staged.Route.Segments.Skip(exit + 1), line.NodeId, HoldShortReason.RunwayCrossing);

        Assert.Equal([RunwayBarRole.Exit, RunwayBarRole.Entry], RolesAt(staged, route, line.NodeId));
        Assert.Equal(line.NodeId, hold.ExemptFromNodeId);
        Assert.Null(route.HoldAtStart());
        Assert.Same(hold, route.HoldAtSegmentEnd(entry - exit - 1));
    }

    [Fact]
    public void HoldAtStart_RouteStartsByEnteringOverTheLine_IsTheHold()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint line, _, int entry) = TwicePassed(staged);
        (TaxiRoute route, HoldShortPoint hold) = Stamped(staged, staged.Route.Segments.Skip(entry + 1), line.NodeId, HoldShortReason.RunwayCrossing);

        Assert.Equal([RunwayBarRole.Entry], RolesAt(staged, route, line.NodeId));
        Assert.Null(hold.ExemptFromNodeId);
        Assert.Same(hold, route.HoldAtStart());
    }

    /// <summary>
    /// A route that starts on the line, going out over it, driven to by a leg from the runway side: the leg makes the way out, and the
    /// line still holds on the way back, in a restored snapshot too.
    /// </summary>
    [Fact]
    public void LegPrependedUpToTheLine_ExemptsTheLegAndHoldsOnTheWayBack()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint line, int exit, int entry) = TwicePassed(staged);
        (TaxiRoute route, HoldShortPoint hold) = Stamped(staged, staged.Route.Segments.Skip(exit + 1), line.NodeId, HoldShortReason.RunwayCrossing);
        DirectionalEdge toLine = staged.Route.Segments[exit].Edge;
        double lengthFt = AircraftLength.ResolveFt(Type);
        Assert.True(Ft(toLine.FromNode.Position, toLine.ToNode.Position) > lengthFt, "the way up to the line is shorter than the aircraft");
        var heading = new TrueHeading(GeoMath.BearingTo(toLine.FromNode.Position, toLine.ToNode.Position));
        LatLon position = GeoMath.ProjectPoint(toLine.ToNode.Position, heading.ToReciprocal(), lengthFt / GeoMath.FeetPerNm);

        TaxiRoute led = TaxiApproachLeg.Prepend(staged.Layout, position, heading, route, lengthFt);

        Assert.Equal(route.Segments.Count + 1, led.Segments.Count);
        Assert.True(VirtualNode.IsVirtualNode(led.Segments[0].Edge.FromNode), "no free-space leg leads to the line");
        AssertHoldsOnlyOnTheWayBack(led, hold.NodeId, entry - exit);
        string json = JsonSerializer.Serialize(led.ToSnapshot());
        TaxiRoute restored = Assert.IsType<TaxiRoute>(TaxiRoute.FromSnapshot(JsonSerializer.Deserialize<TaxiRouteDto>(json)!, staged.Layout));
        AssertHoldsOnlyOnTheWayBack(restored, hold.NodeId, entry - exit);
    }

    private static void AssertHoldsOnlyOnTheWayBack(TaxiRoute route, int lineNodeId, int entrySegment)
    {
        Assert.Null(route.HoldAtSegmentEnd(0));
        Assert.Equal(lineNodeId, route.HoldAtSegmentEnd(entrySegment)?.NodeId);
    }

    [Fact]
    public void RouteTurnsBackAtTheLine_NoPassIsExempt()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint line, int exit, _) = TwicePassed(staged);
        TaxiRouteSegment toLine = staged.Route.Segments[exit];
        (TaxiRoute route, HoldShortPoint hold) = Stamped(staged, [toLine, Reversed(toLine)], line.NodeId, HoldShortReason.RunwayCrossing);

        Assert.Equal([RunwayBarRole.Both], RolesAt(staged, route, line.NodeId));
        Assert.Null(hold.ExemptFromNodeId);
        Assert.Same(hold, route.HoldAtSegmentEnd(0));
    }

    /// <summary>Out over the line, back in over it, then to the line again from the runway and back: that last pass is an entry too.</summary>
    [Fact]
    public void EntryArrivesFromTheNodeTheExitArrivesFrom_NoPassIsExempt()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint line, int exit, _) = TwicePassed(staged);
        TaxiRouteSegment toLine = staged.Route.Segments[exit];
        TaxiRouteSegment past = staged.Route.Segments[exit + 1];
        (TaxiRoute route, HoldShortPoint hold) = Stamped(
            staged,
            [toLine, past, Reversed(past), Reversed(toLine), toLine, Reversed(toLine)],
            line.NodeId,
            HoldShortReason.RunwayCrossing
        );

        Assert.Equal([RunwayBarRole.Exit, RunwayBarRole.Entry, RunwayBarRole.Both], RolesAt(staged, route, line.NodeId));
        Assert.Null(hold.ExemptFromNodeId);
        Assert.All([0, 2, 4], segment => Assert.Same(hold, route.HoldAtSegmentEnd(segment)));
    }

    [Fact]
    public void DestinationRunwaysHold_IsNeverExempt()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        (HoldShortPoint line, int exit, int entry) = TwicePassed(staged);
        (TaxiRoute route, HoldShortPoint hold) = Stamped(
            staged,
            staged.Route.Segments.Take(entry + 1),
            line.NodeId,
            HoldShortReason.DestinationRunway
        );

        Assert.Null(hold.ExemptFromNodeId);
        Assert.Same(hold, route.HoldAtSegmentEnd(exit));
        Assert.Same(hold, route.HoldAtSegmentEnd(entry));
    }

    /// <summary>The route back over the line, with a hold short of D, which the way back crosses, given after it.</summary>
    private Staged? WithHoldShortBetweenThePasses()
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return null;
        }

        output.WriteLine(string.Join(" ", staged.Route.Segments.Select(s => $"{s.TaxiwayName}>{s.ToNodeId}")));
        Send(staged.Engine, "HS D");
        Print(staged);
        return staged;
    }

    /// <summary>
    /// On the way out, at once and just short of the line, what comes next is the hold short of D and not the line the aircraft leaves
    /// by: a bare RES and a bare CROSS both release D and leave the line's hold for the way back.
    /// </summary>
    [Theory]
    [InlineData("RES", 0)]
    [InlineData("RES", 20)]
    [InlineData("CROSS", 0)]
    [InlineData("CROSS", 20)]
    public void HoldShortBetweenThePasses_IsWhatABareReleaseClears(string release, int secondsIntoExit)
    {
        if (WithHoldShortBetweenThePasses() is not { } staged)
        {
            return;
        }

        (HoldShortPoint line, int exit, int entry) = TwicePassed(staged);
        HoldShortPoint taxiway = Assert.Single(staged.Route.HoldShortPoints, h => h.TargetName == "D");
        Assert.InRange(staged.Route.BindingSegmentIndexAhead(taxiway), exit + 1, entry - 1);
        for (int second = 0; second < secondsIntoExit; second++)
        {
            staged.Engine.TickOneSecond();
        }

        Assert.InRange(staged.Route.CurrentSegmentIndex, 0, exit);
        Assert.Same(taxiway, staged.Route.NextHoldShortAhead());
        Assert.True(staged.Route.HasTaxiwayHoldShortAhead());

        Send(staged.Engine, release);

        Assert.True(taxiway.IsCleared, $"{release} did not release the hold short of D");
        Assert.False(line.IsCleared, $"{release} cleared the line of the later crossing");
    }

    /// <summary>A hold short of D in the TAXI itself ends the route at D: that hold, not the line on the way there, comes next.</summary>
    [Fact]
    public void HoldShortEndingTheRoute_ComesNextOnTheWayOut()
    {
        if (RouteWhileExitingAtG("TAXI C G HS D RWY 28L") is not { } staged)
        {
            return;
        }

        HoldShortPoint? next = staged.Route.NextUnclearedHoldShortAhead();
        Assert.Equal("D", next?.TargetName);
        Assert.Equal(staged.Route.Segments[^1].ToNodeId, next?.NodeId);
        Assert.True(staged.Route.HasTaxiwayHoldShortAhead());
    }

    /// <summary>On the segment that leaves the line outward, the line's hold is not the one the aircraft stands at.</summary>
    [Fact]
    public void BareCross_OnTheSegmentLeavingTheLineOutward_ReleasesTheNextHold()
    {
        if (WithHoldShortBetweenThePasses() is not { } staged)
        {
            return;
        }

        (HoldShortPoint line, int exit, _) = TwicePassed(staged);
        staged.Route.CurrentSegmentIndex = exit + 1;

        Send(staged.Engine, "CROSS");

        Assert.True(Assert.Single(staged.Route.HoldShortPoints, h => h.TargetName == "D").IsCleared);
        Assert.False(line.IsCleared);
    }

    /// <summary>
    /// An expedited bare CROSS on the way out marks the hold short it releases, not the line the aircraft leaves by.
    /// </summary>
    [Fact]
    public void BareCrossExpedite_MarksTheHoldItReleases()
    {
        if (WithHoldShortBetweenThePasses() is not { } staged)
        {
            return;
        }

        (HoldShortPoint line, _, _) = TwicePassed(staged);

        Send(staged.Engine, "CROSS EXP");

        Assert.False(line.IsExpedited);
        Assert.True(Assert.Single(staged.Route.HoldShortPoints, h => h.TargetName == "D").IsExpedited);
    }

    /// <summary>
    /// A line passed on the way out is reached as exactly as a cleared one: from farther than the exact arrival and nearer than the loose
    /// one, the aircraft has arrived at neither. Judged at 28R's south line on G, whose edges on both sides are long enough that only
    /// the hold point asks for the exact arrival.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ExemptLine_IsReachedAsExactlyAsAClearedOne(bool exempt)
    {
        if (RouteWhileExitingAtG("TAXI C G RWY 28L") is not { } staged)
        {
            return;
        }

        RouteRunwayBar south = RouteRunwayBars.Of(staged.Layout, staged.Route.Segments).Last(row => row.IsExit);
        TaxiRouteSegment arrival = staged.Route.Segments[south.SegmentIndex];
        var line = new HoldShortPoint
        {
            NodeId = south.NodeId,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = "28R/10L",
            ExemptFromNodeId = exempt ? arrival.FromNodeId : null,
            IsCleared = !exempt,
        };
        var route = new TaxiRoute { Segments = [arrival, staged.Route.Segments[south.SegmentIndex + 1]], HoldShortPoints = [line] };
        var heading = new TrueHeading(arrival.Edge.ArrivalBearing);
        const double shortFt = 40.0;
        staged.Aircraft.Position = GeoMath.ProjectPoint(arrival.Edge.ToNode.Position, heading.ToReciprocal(), shortFt / GeoMath.FeetPerNm);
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
        var navigator = new GroundNavigator { MaxSpeedKts = 10.0 };
        navigator.SetupSegment(route, ctx, _ => true);

        Assert.Equal(line.NodeId, navigator.TargetNodeId);
        Assert.NotEqual(NavigatorResult.ArrivedAtNode, navigator.Tick(ctx, isLastSegment: false, _ => true));
    }
}
