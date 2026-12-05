using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Simulation.GroundTaxi;

/// <summary>
/// YAAT-3423: the bearing a straight's heading-error speed scaling measures the nose against. With the node ahead it is the
/// bearing to the node, which slows the aircraft into an unfilleted bend (the node-abeam case is YAAT-3471).
/// </summary>
public class GroundNavigatorSpeedScalingBearingTests
{
    /// <summary>
    /// The OAK 360 approach (359-1140-360-361, a -31.3 deg unfilleted bend): 15 ft before node 360, 2 ft inside the line with the
    /// nose already 50 deg into the turn (the node about 58 deg off the nose, the steer about 21), the node lies well within 45 deg
    /// of the segment bearing, so the heading-error scaling still reads the bearing to the node: the target is held to that cap
    /// (about 8.9 kt), below both taxi speed and the braking curve (about 9.9 kt).
    /// </summary>
    [Fact]
    public void NodeAhead_OnTheLine_SpeedScalingStillUsesTheBearingToTheNode()
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData(FilletMode.Standard).GetLayout("OAK"));
        int[] ids = [359, 1140, 360, 361];
        List<TaxiRouteSegment> segments = [];
        for (int i = 0; i + 1 < ids.Length; i++)
        {
            GroundNode from = layout.Nodes[ids[i]];
            GroundEdge edge = from.Edges.OfType<GroundEdge>().First(e => e.OtherNode(from).Id == ids[i + 1]);
            segments.Add(new TaxiRouteSegment { Edge = edge.Directed(from, edge.OtherNode(from)), TaxiwayName = edge.TaxiwayName });
        }

        var route = new TaxiRoute
        {
            Segments = segments,
            HoldShortPoints = [],
            CurrentSegmentIndex = 1,
        };
        DirectionalEdge seg = route.Segments[1].Edge;
        double bearingDeg = GeoMath.BearingTo(seg.FromNode.Position, seg.ToNode.Position);
        LatLon onLine = GeoMath.ProjectPointRaw(seg.ToNode.Position, bearingDeg + 180.0, 15.0 / GeoMath.FeetPerNm);
        LatLon start = GeoMath.ProjectPointRaw(onLine, bearingDeg - 90.0, 2.0 / GeoMath.FeetPerNm);
        var aircraft = new AircraftState
        {
            Callsign = "NAVPIN",
            AircraftType = "B738",
            Position = start,
            TrueHeading = new TrueHeading(bearingDeg - 50.0),
            TrueTrack = new TrueHeading(bearingDeg - 50.0),
            IndicatedAirspeed = 15.0,
            Altitude = 9,
            IsOnGround = true,
        };
        var ctx = new PhaseContext
        {
            ActiveRunways = ActiveRunways.Empty,
            Aircraft = aircraft,
            Targets = aircraft.Targets,
            Category = AircraftCategory.Jet,
            DeltaSeconds = 0.25,
            Runway = null,
            FieldElevation = 0,
            GroundLayout = layout,
            Logger = NullLogger.Instance,
            TurnModel = TurnModel.Ramp,
        };
        var nav = new GroundNavigator { MaxSpeedKts = 15.0 };
        nav.SetupSegment(route, ctx, _ => true);
        NavigatorResult result = nav.Tick(ctx, isLastSegment: false, _ => true);
        NavTickDiag diag = Assert.IsType<NavTickDiag>(nav.LastTickDiag);
        double toNodeDeg = GeoMath.AbsBearingDifference(aircraft.TrueHeading.Degrees, GeoMath.BearingTo(aircraft.Position, seg.ToNode.Position));
        double nodeCapKts = 15.0 * Math.Max(0.03, 1.0 - Math.Pow(Math.Clamp(toNodeDeg / 90.0, 0.0, 1.0), 2));
        Assert.Equal(NavigatorResult.Navigating, result);
        Assert.True(
            diag.TargetSpeedKts <= nodeCapKts + 1e-6,
            $"target {diag.TargetSpeedKts:F3} kt over the node-bearing cap {nodeCapKts:F3} kt (node {toNodeDeg:F1} deg off the nose, "
                + $"steer {diag.AngleDiffDeg:F1} deg off, braking {diag.BrakingLimitKts:F3} kt)"
        );
        Assert.True(diag.TargetSpeedKts < 15.0, $"target {diag.TargetSpeedKts:F3} kt is not below taxi speed");
        Assert.True(
            diag.TargetSpeedKts < diag.BrakingLimitKts - 0.5,
            $"target {diag.TargetSpeedKts:F3} kt is the braking curve's {diag.BrakingLimitKts:F3} kt, not the node-bearing cap {nodeCapKts:F3} kt"
        );
    }
}
