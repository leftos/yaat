using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// Pins <see cref="TaxiRoute.TruncateAt"/> keeping the hold-short on the route's own start node. A route that begins at a
/// runway bar the aircraft stands at carries that bar on <c>Segments[0].FromNodeId</c> and no segment ends there, so a filter
/// on segment To-nodes alone drops it: a controller preview cut at the first segment would lose the crossing the aircraft is
/// parked at.
/// </summary>
public class TruncateAtStartBarTests(ITestOutputHelper output)
{
    private const string Callsign = "TRUNC";
    private const string AircraftType = "B738";

    /// <summary>The runway whose bar the start-bar route begins at.</summary>
    private const string StartRunway = "28L";

    /// <summary>The taxiway the start bar sits on, and the route's first taxiway.</summary>
    private const string CrossingTaxiway = "E";

    /// <summary>The runway the start-bar route taxis on to, past the start bar.</summary>
    private const string DestinationRunway = "28R";

    /// <summary>A clearance from the 28L bar across it to 28R: the route starts at the bar and runs on past it.</summary>
    private const string AcrossTheBarClearance = "TAXI E RWY 28R";

    /// <summary>A clearance from spot 2: the route's start node is no runway bar.</summary>
    private const string FromSpotClearance = "TAXI A A1 1R";

    /// <summary>The route from spot 2 across 28L and 28R, both crossings cleared.</summary>
    private const string ClearedCrossingsClearance = "TAXI A E CROSS 28L 28R RWY 19R";

    /// <summary>A route that begins at a runway bar the aircraft stands at, with that bar's node id.</summary>
    private readonly record struct StartBarFixture(TaxiRoute Route, int BarId);

    /// <summary>
    /// Row 1: with the aircraft standing at the 28L bar and no approach leg into the route, a cut at the first segment's end
    /// keeps the bar at the start node — the one hold-short no kept segment ends at.
    /// </summary>
    [Fact]
    public void TruncateAfterTheFirstSegment_KeepsTheStartBar()
    {
        if (BuildStartBarRoute() is not { } start)
        {
            return;
        }

        TaxiRoute cut = start.Route.TruncateAt(start.Route.Segments[0].ToNodeId);

        Assert.Contains(cut.HoldShortPoints, hold => hold.NodeId == start.BarId);
    }

    /// <summary>
    /// Row 2: cut further along the route, the start bar is kept too.
    /// </summary>
    [Fact]
    public void TruncateFurtherAlong_KeepsTheStartBar()
    {
        if (BuildStartBarRoute() is not { } start)
        {
            return;
        }

        TaxiRoute cut = start.Route.TruncateAt(start.Route.Segments[^2].ToNodeId);

        Assert.Contains(cut.HoldShortPoints, hold => hold.NodeId == start.BarId);
    }

    /// <summary>
    /// Row 3: a route that does not begin at a bar is unaffected — no hold-short sits at its start node, before or after a cut.
    /// </summary>
    [Fact]
    public void TruncateOfARouteStartingElsewhere_AddsNoStartBar()
    {
        TaxiRoute? route = BuildFromSpotRoute(FromSpotClearance);
        if (route is null)
        {
            return;
        }

        int startNode = route.Segments[0].FromNodeId;
        Assert.DoesNotContain(route.HoldShortPoints, hold => hold.NodeId == startNode);

        TaxiRoute cut = route.TruncateAt(route.Segments[0].ToNodeId);

        Assert.DoesNotContain(cut.HoldShortPoints, hold => hold.NodeId == startNode);
    }

    /// <summary>
    /// Row 4: a start bar that has been cleared is kept, and kept cleared.
    /// </summary>
    [Fact]
    public void Truncate_KeepsAClearedStartBarCleared()
    {
        if (BuildStartBarRoute() is not { } start)
        {
            return;
        }

        HoldShortPoint bar = Assert.Single(start.Route.HoldShortPoints, hold => hold.NodeId == start.BarId);
        bar.IsCleared = true;

        TaxiRoute cut = start.Route.TruncateAt(start.Route.Segments[0].ToNodeId);

        HoldShortPoint kept = Assert.Single(cut.HoldShortPoints, hold => hold.NodeId == start.BarId);
        Assert.True(kept.IsCleared, "the kept start bar came back armed");
    }

    /// <summary>
    /// Row 5: a bar a kept segment ends at is kept, as before — a cut at the route's 28L crossing keeps that crossing.
    /// </summary>
    [Fact]
    public void TruncateAtABarOnTheWay_KeepsThatBar()
    {
        TaxiRoute? route = BuildFromSpotRoute(ClearedCrossingsClearance);
        if (route is null)
        {
            return;
        }

        HoldShortPoint crossing = Assert.Single(route.HoldShortPoints, hold => SfoGroundHarness.HoldShortMatches(hold, StartRunway));

        TaxiRoute cut = route.TruncateAt(crossing.NodeId);

        Assert.Contains(cut.HoldShortPoints, hold => hold.NodeId == crossing.NodeId);
    }

    /// <summary>
    /// Row 6: a bar past the cut is dropped, as before — the 28R destination bar does not survive a cut at the first segment.
    /// </summary>
    [Fact]
    public void TruncateBeforeABar_DropsIt()
    {
        if (BuildStartBarRoute() is not { } start)
        {
            return;
        }

        HoldShortPoint destination = Assert.Single(start.Route.HoldShortPoints, hold => hold.Reason == HoldShortReason.DestinationRunway);
        Assert.NotEqual(start.BarId, destination.NodeId);

        TaxiRoute cut = start.Route.TruncateAt(start.Route.Segments[0].ToNodeId);

        Assert.DoesNotContain(cut.HoldShortPoints, hold => hold.NodeId == destination.NodeId);
    }

    /// <summary>
    /// Resolves the route of a <see cref="AircraftType"/> standing at SFO's 28L bar on E, nose on the line and facing the
    /// runway, cleared across it to 28R. Asserts the route starts at that bar with no approach leg and holds there before the
    /// cut. Null when the fixture's navdata or layout is unavailable.
    /// </summary>
    private StartBarFixture? BuildStartBarRoute()
    {
        SfoGround? built = SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off);
        if (built is null)
        {
            output.WriteLine("SKIP: SFO layout or navdata unavailable");
            return null;
        }

        SfoGround ground = built.Value;
        GroundNode bar =
            TestLayoutNodes.RunwayHoldShortOnTaxiway(ground.Layout, StartRunway, CrossingTaxiway)
            ?? throw new InvalidOperationException($"SFO layout has no {StartRunway} hold-short on taxiway {CrossingTaxiway}");
        AircraftState aircraft = SpawnAtTheBar(ground, bar);

        CommandResult result = ground.Engine.SendCommand(Callsign, AcrossTheBarClearance);
        Assert.True(result.Success, $"'{AcrossTheBarClearance}' from the {StartRunway} bar was rejected: {result.Message}");
        TaxiRoute route =
            aircraft.Ground.AssignedTaxiRoute
            ?? throw new InvalidOperationException($"'{AcrossTheBarClearance}' assigned the aircraft no taxi route");
        SfoGroundHarness.DumpRoute(output, route);

        Assert.True(route.Segments.Count >= 3, $"the route has {route.Segments.Count} segment(s): no segment past the start bar to cut at");
        Assert.True(
            bar.Id == route.Segments[0].FromNodeId,
            $"the route starts at node {route.Segments[0].FromNodeId}, not the {StartRunway} bar {bar.Id} the aircraft stands on "
                + $"(segments: {string.Join(" ", route.Segments.Select(segment => $"{segment.FromNodeId}->{segment.ToNodeId}"))})"
        );
        Assert.Single(route.HoldShortPoints, hold => hold.NodeId == bar.Id);
        return new StartBarFixture(route, bar.Id);
    }

    /// <summary>Resolves a route from a <see cref="AircraftType"/> on SFO spot 2. Null when the fixture is unavailable.</summary>
    private TaxiRoute? BuildFromSpotRoute(string clearance)
    {
        SfoGround? built = SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off);
        if (built is null)
        {
            output.WriteLine("SKIP: SFO layout or navdata unavailable");
            return null;
        }

        SfoGround ground = built.Value;
        AircraftState aircraft = SfoGroundHarness.SpawnAtSpot(ground, Callsign, AircraftType, "2");

        CommandResult result = ground.Engine.SendCommand(Callsign, clearance);
        Assert.True(result.Success, $"'{clearance}' from spot 2 was rejected: {result.Message}");
        TaxiRoute route =
            aircraft.Ground.AssignedTaxiRoute ?? throw new InvalidOperationException($"'{clearance}' assigned the aircraft no taxi route");
        SfoGroundHarness.DumpRoute(output, route);
        return route;
    }

    /// <summary>
    /// Spawns a <see cref="AircraftType"/> on <paramref name="bar"/> itself, facing the runway, so the route it is cleared on
    /// begins at the bar's node with no approach leg.
    /// </summary>
    private static AircraftState SpawnAtTheBar(SfoGround ground, GroundNode bar) =>
        SfoGroundHarness.SpawnAt(
            ground,
            Callsign,
            AircraftType,
            (bar, new TrueHeading(FacingTheRunwayDeg(ground.Layout, bar))),
            new HoldingInPositionPhase()
        );

    /// <summary>The heading along <paramref name="bar"/>'s taxiway toward its runway's centerline.</summary>
    private static double FacingTheRunwayDeg(AirportGroundLayout layout, GroundNode bar)
    {
        if (bar.RunwayId is not { } barRunwayId)
        {
            throw new InvalidOperationException($"SFO layout's bar {bar.Id} names no runway");
        }

        GroundRunway runway =
            layout.Runways.FirstOrDefault(candidate => candidate.Id.Overlaps(barRunwayId))
            ?? throw new InvalidOperationException($"SFO layout has no ground runway for bar {bar.Id}");

        var near = new LatLon(runway.Coordinates[0].Lat, runway.Coordinates[0].Lon);
        var far = new LatLon(runway.Coordinates[^1].Lat, runway.Coordinates[^1].Lon);
        GroundNode toward = bar
            .Edges.Where(edge => !edge.IsRunwayCenterline)
            .Select(edge => edge.OtherNode(bar))
            .MinBy(node => GeoMath.DistanceToSegmentFt(node.Position, near, far))!;
        return GeoMath.BearingTo(bar.Position, toward.Position);
    }
}
