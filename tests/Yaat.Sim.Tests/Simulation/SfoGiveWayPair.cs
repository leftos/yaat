using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>
/// UAL2237 giving way to UAL926 at SFO, as <see cref="SfoGiveWayPrefixFixture"/> restores them: what the tests of that pair
/// share to command it, place it and measure it.
/// </summary>
internal static class SfoGiveWayPair
{
    internal const string HeldCallsign = "UAL2237";
    internal const string TrafficCallsign = "UAL926";

    /// <summary>The node where N leaves F, which UAL926 passes eastbound along F.</summary>
    internal const int NFromFNodeId = 280;

    /// <summary>The far end of N's first edge from <see cref="NFromFNodeId"/>, 617 ft along it.</summary>
    internal const int NFirstEdgeEndNodeId = 715;

    internal static TaxiRoute NewRoute(List<TaxiRouteSegment> segments) =>
        new()
        {
            Segments = segments,
            HoldShortPoints = [],
            CurrentSegmentIndex = 0,
        };

    internal static TaxiRouteSegment Reversed(TaxiRouteSegment segment) =>
        new() { TaxiwayName = segment.TaxiwayName, Edge = segment.Edge.Edge.Directed(segment.Edge.ToNode, segment.Edge.FromNode) };

    internal static double ChordFt(DirectionalEdge edge) => GeoMath.DistanceNm(edge.FromNode.Position, edge.ToNode.Position) * GeoMath.FeetPerNm;

    /// <summary>
    /// Puts <paramref name="aircraft"/> <paramref name="pastFt"/> along <paramref name="route"/>'s chords from its start node, facing
    /// along the chord it stands on, with the route's cursor on that segment.
    /// </summary>
    internal static void PlaceAlong(AircraftState aircraft, TaxiRoute route, double pastFt)
    {
        double leftFt = pastFt;
        for (int i = 0; i < route.Segments.Count; i++)
        {
            DirectionalEdge edge = route.Segments[i].Edge;
            if ((leftFt <= ChordFt(edge)) || (i == route.Segments.Count - 1))
            {
                var heading = new TrueHeading(GeoMath.BearingTo(edge.FromNode.Position, edge.ToNode.Position));
                route.CurrentSegmentIndex = i;
                aircraft.Position = GeoMath.ProjectPoint(edge.FromNode.Position, heading, leftFt / GeoMath.FeetPerNm);
                aircraft.TrueHeading = heading;
                return;
            }

            leftFt -= ChordFt(edge);
        }
    }

    /// <summary>
    /// Removes UAL512 from the scene: released by the RES of t=1915 it is no longer the 1R queue's lead, but taxiing away on 1L
    /// toward 28L (measured at the band second: TaxiingPhase, 29.5 kt on heading 27.63 at 37.613568376, -122.374301981).
    /// </summary>
    internal static void RemoveUal512(SimulationEngine engine)
    {
        Assert.IsType<AircraftState>(engine.FindAircraft("UAL512"));
        engine.DeleteAircraft("UAL512", "test setup");
    }

    /// <summary>Clears UAL2237 across 1R; sent after its taxi clearance.</summary>
    internal static void CrossOneRight(SimulationEngine engine)
    {
        CommandResult cross = engine.SendCommand(HeldCallsign, "CROSS 1R");
        Assert.True(cross.Success, cross.Message);
    }

    /// <summary>
    /// The first second after the fixture's replay cutoff the pair is 60-120 degrees apart: UAL926 turning, UAL2237 held short at 118.
    /// </summary>
    internal const int FirstBandSecond = SfoGiveWayPrefixFixture.FirstBandSecond;

    /// <summary>A TAXI onto F that runs back along UAL926's route past where it stands at <see cref="FirstBandSecond"/>.</summary>
    internal const string HeadOnTaxi = "TAXI GL L F A #1144";

    /// <summary>
    /// Restores the band state <see cref="SfoGiveWayPrefixFixture"/> made once for the test class, so UAL2237 is held short at
    /// <see cref="FirstBandSecond"/>, and runs <paramref name="test"/> there.
    /// </summary>
    internal static void RunInBand(SfoGiveWayPrefixFixture prefix, Action<SimulationEngine, AirportGroundLayout> test)
    {
        if (prefix.Layout is not { } layout)
        {
            return;
        }

        TestVnasData.EnsureInitialized();
        test(Assert.IsType<SimulationEngine>(prefix.NewEngine()), layout);
    }

    internal static bool InCrossingBand(AircraftState held, AircraftState traffic)
    {
        double apart = Math.Abs(held.TrueHeading.Degrees - traffic.TrueHeading.Degrees);
        return Math.Min(apart, 360 - apart) is >= 60 and <= 120;
    }

    internal static bool HasDeferral(AircraftState held) => held.DeferredDispatches.Exists(d => d.GiveWayTarget == TrafficCallsign);

    internal static DeferredDispatch Defer(SimulationEngine engine, AircraftState held, string command)
    {
        CommandResult result = engine.SendCommand(HeldCallsign, command);
        Assert.True(result.Success, result.Message);
        return Assert.Single(held.DeferredDispatches, d => d.GiveWayTarget == TrafficCallsign);
    }

    internal static TaxiRoute? Preview(SimulationEngine engine, AircraftState held, DeferredDispatch deferral) =>
        engine.PreviewDeferredTaxiRoute(held, deferral.Payload.Blocks[0].Commands.OfType<TaxiCommand>().First(), deferral.IsScenarioScripted);

    internal static TaxiCommand TaxiOf(string command) =>
        Assert.IsType<TaxiCommand>(Assert.Single(Assert.Single(CommandParser.ParseCompound(command).Value!.Blocks).Commands));

    internal static TaxiRoute RouteOf(AircraftState aircraft)
    {
        TaxiRoute? route = FollowingPhase.DrivenRouteOf(aircraft) ?? aircraft.Ground.AssignedTaxiRoute;
        Assert.True(route is not null, $"{aircraft.Callsign} has no taxi route");
        return route;
    }

    /// <summary>
    /// How far (ft) the aircraft's centre is past <paramref name="nodeId"/> along its taxi route, negative while short of it,
    /// measured here from the route's geometry: on the segment into the node, the signed along-track distance from the node
    /// along that segment's chord; on an earlier segment, minus the straight distance to the node; past it, the chords of the
    /// segments from the node to the current one plus the signed along-track distance along the current one's chord.
    /// </summary>
    internal static double CentrePastFt(AircraftState aircraft, int nodeId)
    {
        TaxiRoute route = RouteOf(aircraft);
        int intoNode = route.Segments.FindIndex(s => s.ToNodeId == nodeId);
        Assert.True(intoNode >= 0, $"{aircraft.Callsign}'s route never passes node {nodeId}");
        int current = Math.Clamp(route.CurrentSegmentIndex, 0, route.Segments.Count - 1);
        LatLon node = route.Segments[intoNode].Edge.ToNode.Position;
        if (current < intoNode)
        {
            return -GeoMath.DistanceNm(aircraft.Position, node) * GeoMath.FeetPerNm;
        }

        if (current == intoNode)
        {
            return AlongChordFt(aircraft.Position, route.Segments[intoNode].Edge.FromNode.Position, node, node);
        }

        double pastFt = 0;
        for (int i = intoNode + 1; i < current; i++)
        {
            pastFt += GeoMath.DistanceNm(route.Segments[i].Edge.FromNode.Position, route.Segments[i].Edge.ToNode.Position) * GeoMath.FeetPerNm;
        }

        DirectionalEdge edge = route.Segments[current].Edge;
        return pastFt + AlongChordFt(aircraft.Position, edge.FromNode.Position, edge.ToNode.Position, edge.FromNode.Position);
    }

    /// <summary>
    /// The signed distance (ft) of <paramref name="point"/> past <paramref name="origin"/> along the chord <paramref name="from"/> →
    /// <paramref name="to"/>.
    /// </summary>
    internal static double AlongChordFt(LatLon point, LatLon from, LatLon to, LatLon origin) =>
        GeoMath.AlongTrackDistanceNm(point, origin, new TrueHeading(GeoMath.BearingTo(from, to))) * GeoMath.FeetPerNm;

    internal static double HalfSpanFt(string aircraftType) =>
        (FaaAircraftDatabase.Get(aircraftType)?.WingspanFt ?? AircraftFootprint.ResolveWingspanFt(aircraftType)) / 2.0;
}
