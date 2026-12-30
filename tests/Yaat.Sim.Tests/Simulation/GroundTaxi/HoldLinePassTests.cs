using System.Text.Json;
using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Which pass of a runway hold line a taxi route holds at, on real KOAK: a C172 leaving 28R at G and sent back over 28R on G meets
/// G's line twice, first leaving the runway and then coming back to cross it.
/// </summary>
public sealed class HoldLinePassTests(ITestOutputHelper output)
{
    private const string Callsign = "ARR1";
    private const string Type = "C172";
    private const int MaxSeconds = 900;

    private sealed record Staged(AirportGroundLayout Layout, TaxiRoute Route);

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
        var staged = new Staged(aircraft.Ground.Layout!, Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute));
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
}
