using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Simulation.Snapshots;

namespace Yaat.Sim.Tests;

/// <summary>
/// The establish-straight gate arms by how the aircraft reached the straight (YAAT-3423 / YAAT-3424): after a pivot or a sharp
/// corner, or at or below <see cref="GroundNavigator.ReacquireSpeedKts"/> as the straight begins (a start from rest), never on
/// a rollout exit at speed or a gentle node taken at speed; once armed it disarms back within
/// <see cref="GroundNavigator.ReacquireOffsetFt"/> of the line. Flown on real OAK and SFO taxiway straights (<see cref="RealRoute"/>).
/// </summary>
public class GroundNavigatorReacquireArmingTests
{
    /// <summary>The shortest plain taxiway straight a two-segment route here is built from (ft).</summary>
    private const double MinLegFt = 60.0;

    /// <summary>The shortest straight the from-rest disarm test converges on (ft).</summary>
    private const double MinConvergenceLegFt = 300.0;

    [Fact]
    public void StraightStartingRouteFromRest_ArmsGate()
    {
        TaxiRoute route = RealStraight(MinLegFt);
        GroundNavigator nav = SetUp(route, 0, speedKts: 0.0, offsetFt: 0.0);
        Assert.True(nav.ReacquireArmed);
    }

    [Fact]
    public void FromNodeTurnAtEntryAlignmentThreshold_ArmsGate()
    {
        // Over the threshold: a real corner just over 45 deg is filleted, so the first straight pair turning more than it, up to
        // 120 deg.
        TaxiRoute route = RealRoute(GroundNavigator.EntryAlignmentThresholdDeg + 1e-6, 120.0);
        GroundNavigator nav = SetUp(route, 1, speedKts: 15.0, offsetFt: 0.0);
        Assert.True(nav.ReacquireArmed);
    }

    [Fact]
    public void AtReacquireSpeedAsStraightBegins_ArmsGate()
    {
        TaxiRoute route = RealRoute(5.0, 30.0);
        GroundNavigator nav = SetUp(route, 1, speedKts: GroundNavigator.ReacquireSpeedKts, offsetFt: 0.0);
        Assert.True(nav.ReacquireArmed);
    }

    [Fact]
    public void RolloutExitAtSpeed_OntoFirstSegment_DoesNotArmGate()
    {
        TaxiRoute route = RealStraight(MinLegFt);
        GroundNavigator nav = SetUp(route, 0, speedKts: 30.0, offsetFt: 0.0);
        Assert.False(nav.ReacquireArmed);
    }

    [Theory]
    [InlineData(0.2, 2.0)]
    [InlineData(8.0, 16.0)]
    [InlineData(35.0, 44.9)]
    public void GentleChainNodeAtSpeed_DoesNotArmGate(double minTurnDeg, double maxTurnDeg)
    {
        TaxiRoute route = RealRoute(minTurnDeg, maxTurnDeg);
        GroundNavigator nav = SetUp(route, 1, speedKts: 20.0, offsetFt: 0.0);
        Assert.False(nav.ReacquireArmed);
    }

    /// <summary>
    /// The gate is decided once per straight, on its set-up: a mid-segment re-plan (a clearance arriving) at or below
    /// <see cref="GroundNavigator.ReacquireSpeedKts"/> leaves a straight entered at speed unarmed.
    /// </summary>
    [Fact]
    public void MidSegmentRefreshAtReacquireSpeed_LeavesUnarmedStraightUnarmed()
    {
        TaxiRoute route = RealRoute(5.0, 30.0);
        route.CurrentSegmentIndex = 1;
        DirectionalEdge edge = route.Segments[1].Edge;
        (AircraftState aircraft, PhaseContext ctx) = Fixture(
            edge.FromNode.Position,
            GeoMath.BearingTo(edge.FromNode.Position, edge.ToNode.Position),
            20.0
        );
        var nav = new GroundNavigator { MaxSpeedKts = 30.0 };
        nav.SetupSegment(route, ctx, _ => true);
        Assert.False(nav.ReacquireArmed);

        aircraft.IndicatedAirspeed = GroundNavigator.ReacquireSpeedKts - 1.0;
        nav.RefreshSpeedConstraints(route, ctx, _ => true);
        Assert.False(nav.ReacquireArmed);
    }

    /// <summary>
    /// From rest 12 ft off the line the gate is armed and holds the target to the re-acquire speed; once the aircraft is within
    /// <see cref="GroundNavigator.ReacquireOffsetFt"/> of the line it disarms and stays disarmed.
    /// </summary>
    [Fact]
    public void ArmedGate_OffsetFallsWithinReacquireOffset_Disarms()
    {
        TaxiRoute route = RealStraight(MinConvergenceLegFt);
        (AircraftState aircraft, PhaseContext ctx) = Fixture(StartOf(route, 12.0), SegmentBearingDeg(route), 0.0);
        var nav = new GroundNavigator { MaxSpeedKts = 20.0 };
        nav.SetupSegment(route, ctx, _ => true);
        Assert.True(nav.ReacquireArmed);

        bool disarmed = false;
        for (int i = 0; (i < 400) && !disarmed; i++)
        {
            FlightPhysics.Update(aircraft, ctx.DeltaSeconds);
            nav.Tick(ctx, isLastSegment: true, _ => true);
            double offsetFt = OffsetFt(route, aircraft.Position);
            disarmed = !nav.ReacquireArmed;
            Assert.True(disarmed || (offsetFt > GroundNavigator.ReacquireOffsetFt), $"armed at {offsetFt:F1} ft off the line");
            Assert.True(disarmed || (aircraft.Targets.TargetSpeed is not { } target) || (target <= GroundNavigator.ReacquireSpeedKts));
        }

        Assert.True(disarmed, "the gate never disarmed");
        Assert.True(OffsetFt(route, aircraft.Position) <= GroundNavigator.ReacquireOffsetFt);
    }

    /// <summary>
    /// The gate's decision survives a snapshot: armed on a fresh straight from rest 12 ft off the line, snapshotted a few
    /// seconds in while still off it, restored through JSON and set up again (the restore resume), the restored navigator is
    /// still armed and publishes the same target speed as the one never interrupted.
    /// </summary>
    [Fact]
    public void ReacquireGate_SnapshotRoundTrip_KeepsTheDecision()
    {
        TaxiRoute route = RealStraight(MinConvergenceLegFt);
        (AircraftState aircraft, PhaseContext ctx) = Fixture(StartOf(route, 12.0), SegmentBearingDeg(route), 0.0);
        var nav = new GroundNavigator { MaxSpeedKts = 20.0 };
        nav.SetupSegment(route, ctx, _ => true);
        Assert.True(nav.ReacquireArmed);
        for (int i = 0; i < 8; i++)
        {
            nav.Tick(ctx, isLastSegment: true, _ => true);
            FlightPhysics.Update(aircraft, ctx.DeltaSeconds);
        }

        Assert.True(nav.ReacquireArmed, $"disarmed before the snapshot, {OffsetFt(route, aircraft.Position):F1} ft off the line");
        string json = JsonSerializer.Serialize(nav.ToSnapshot(), RecordingJsonOptions.Default);
        (AircraftState twin, PhaseContext twinCtx) = Fixture(aircraft.Position, aircraft.TrueHeading.Degrees, aircraft.IndicatedAirspeed);
        twin.TrueTrack = aircraft.TrueTrack;
        var restored = GroundNavigator.FromSnapshot(
            Assert.IsType<GroundNavigatorDto>(JsonSerializer.Deserialize<GroundNavigatorDto>(json, RecordingJsonOptions.Default))
        );
        restored.SetupSegment(route, twinCtx, _ => true);

        nav.Tick(ctx, isLastSegment: true, _ => true);
        restored.Tick(twinCtx, isLastSegment: true, _ => true);
        Assert.True(restored.ReacquireArmed, "the restored navigator lost the armed gate");
        Assert.Equal(aircraft.Targets.TargetSpeed, twin.Targets.TargetSpeed);
    }

    /// <summary>
    /// An unarmed decision survives a snapshot too: a straight entered at speed 12 ft off the line is unarmed, and slowed to at
    /// or below <see cref="GroundNavigator.ReacquireSpeedKts"/> while still off the line it stays so; restored through JSON and
    /// set up again, the restored navigator keeps the unarmed decision instead of re-deciding it from the restored speed, which
    /// would arm it.
    /// </summary>
    [Fact]
    public void ReacquireGate_SnapshotRoundTrip_KeepsAnUnarmedDecision()
    {
        TaxiRoute route = RealStraight(MinConvergenceLegFt);
        (AircraftState aircraft, PhaseContext ctx) = Fixture(StartOf(route, 12.0), SegmentBearingDeg(route), 20.0);
        var nav = new GroundNavigator { MaxSpeedKts = 30.0 };
        nav.SetupSegment(route, ctx, _ => true);
        Assert.False(nav.ReacquireArmed);
        aircraft.IndicatedAirspeed = GroundNavigator.ReacquireSpeedKts - 1.0;
        nav.Tick(ctx, isLastSegment: true, _ => true);
        FlightPhysics.Update(aircraft, ctx.DeltaSeconds);

        Assert.True(aircraft.GroundSpeed <= GroundNavigator.ReacquireSpeedKts, $"still at {aircraft.GroundSpeed:F1} kt");
        Assert.True(OffsetFt(route, aircraft.Position) > GroundNavigator.ReacquireOffsetFt, "back on the line before the snapshot");
        Assert.False(nav.ReacquireArmed);
        string json = JsonSerializer.Serialize(nav.ToSnapshot(), RecordingJsonOptions.Default);
        (AircraftState twin, PhaseContext twinCtx) = Fixture(aircraft.Position, aircraft.TrueHeading.Degrees, aircraft.IndicatedAirspeed);
        twin.TrueTrack = aircraft.TrueTrack;
        var restored = GroundNavigator.FromSnapshot(
            Assert.IsType<GroundNavigatorDto>(JsonSerializer.Deserialize<GroundNavigatorDto>(json, RecordingJsonOptions.Default))
        );
        restored.SetupSegment(route, twinCtx, _ => true);

        restored.Tick(twinCtx, isLastSegment: true, _ => true);
        Assert.False(restored.ReacquireArmed, "the restored navigator re-decided the gate from its restored speed");
    }

    private static GroundNavigator SetUp(TaxiRoute route, int index, double speedKts, double offsetFt)
    {
        route.CurrentSegmentIndex = index;
        DirectionalEdge edge = route.Segments[index].Edge;
        double bearing = GeoMath.BearingTo(edge.FromNode.Position, edge.ToNode.Position);
        LatLon position = GeoMath.ProjectPoint(edge.FromNode.Position, new TrueHeading(bearing - 90.0), offsetFt / GeoMath.FeetPerNm);
        (_, PhaseContext ctx) = Fixture(position, bearing, speedKts);
        var nav = new GroundNavigator { MaxSpeedKts = 30.0 };
        nav.SetupSegment(route, ctx, _ => true);
        return nav;
    }

    /// <summary>The first segment's start, <paramref name="offsetFt"/> to the left of its line.</summary>
    private static LatLon StartOf(TaxiRoute route, double offsetFt) =>
        GeoMath.ProjectPoint(
            route.Segments[0].Edge.FromNode.Position,
            new TrueHeading(SegmentBearingDeg(route) - 90.0),
            offsetFt / GeoMath.FeetPerNm
        );

    private static double SegmentBearingDeg(TaxiRoute route) =>
        GeoMath.BearingTo(route.Segments[0].Edge.FromNode.Position, route.Segments[0].Edge.ToNode.Position);

    private static double OffsetFt(TaxiRoute route, LatLon position)
    {
        DirectionalEdge edge = route.Segments[0].Edge;
        var heading = new TrueHeading(GeoMath.BearingTo(edge.FromNode.Position, edge.ToNode.Position));
        return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(position, edge.FromNode.Position, heading)) * GeoMath.FeetPerNm;
    }

    /// <summary>The first plain OAK taxiway straight (in node order) of at least <paramref name="minFt"/>, as a one-segment route.</summary>
    private static TaxiRoute RealStraight(double minFt)
    {
        GroundEdge edge = PlainStraights("OAK", minFt).First();
        return new TaxiRoute { Segments = [Seg(edge, edge.Nodes[0])], HoldShortPoints = [] };
    }

    /// <summary>
    /// The first pair (in node order, OAK then SFO) of plain taxiway straights of at least <see cref="MinLegFt"/> each, meeting at
    /// a node turning between <paramref name="minTurnDeg"/> and <paramref name="maxTurnDeg"/>, as a two-segment route.
    /// </summary>
    private static TaxiRoute RealRoute(double minTurnDeg, double maxTurnDeg) =>
        RealRouteAt("OAK", minTurnDeg, maxTurnDeg)
        ?? RealRouteAt("SFO", minTurnDeg, maxTurnDeg)
        ?? throw new Xunit.Sdk.XunitException($"no two plain OAK or SFO straights meet at a node turning {minTurnDeg}-{maxTurnDeg} deg");

    private static TaxiRoute? RealRouteAt(string airport, double minTurnDeg, double maxTurnDeg)
    {
        List<GroundEdge> plain = PlainStraights(airport, MinLegFt);
        ILookup<int, GroundEdge> byNode = plain.SelectMany(e => e.Nodes.Select(n => (n.Id, e))).ToLookup(p => p.Id, p => p.e);
        foreach (GroundEdge first in plain)
        {
            foreach (GroundNode from in first.Nodes)
            {
                TaxiRouteSegment into = Seg(first, from);
                GroundNode node = into.Edge.ToNode;
                foreach (GroundEdge second in byNode[node.Id].Where(e => e != first))
                {
                    TaxiRouteSegment outOf = Seg(second, node);
                    double turnDeg = GeoMath.AbsBearingDifference(into.Edge.ArrivalBearing, outOf.Edge.DepartureBearing);
                    if ((turnDeg >= minTurnDeg) && (turnDeg <= maxTurnDeg))
                    {
                        return new TaxiRoute { Segments = [into, outOf], HoldShortPoints = [] };
                    }
                }
            }
        }

        return null;
    }

    private static List<GroundEdge> PlainStraights(string airport, double minFt)
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout layout = Assert.IsType<AirportGroundLayout>(new TestAirportGroundData(FilletMode.Standard).GetLayout(airport));
        return
        [
            .. layout
                .Edges.Where(e =>
                    (e.IntermediatePoints.Count == 0)
                    && !e.IsRunwayCenterline
                    && !e.IsRunwayCrossingLink
                    && !e.IsRamp
                    && (e.Nodes[0].Id != e.Nodes[1].Id)
                    && ((e.DistanceNm * GeoMath.FeetPerNm) >= minFt)
                )
                .OrderBy(e => e.Nodes[0].Id)
                .ThenBy(e => e.Nodes[1].Id),
        ];
    }

    private static TaxiRouteSegment Seg(GroundEdge edge, GroundNode from) =>
        new() { Edge = edge.Directed(from, edge.OtherNode(from)), TaxiwayName = edge.TaxiwayName };

    private static (AircraftState Aircraft, PhaseContext Ctx) Fixture(LatLon position, double headingDeg, double speedKts)
    {
        var aircraft = new AircraftState
        {
            Callsign = "NAVARM",
            AircraftType = "B738",
            Position = position,
            TrueHeading = new TrueHeading(headingDeg),
            IndicatedAirspeed = speedKts,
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
            GroundLayout = null,
            Logger = NullLogger.Instance,
        };
        return (aircraft, ctx);
    }
}
