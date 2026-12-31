using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;

namespace Yaat.Sim.Tests.Simulation;

/// <summary>The same-edge head-on's mutual stop: two C172s on one straight SFO taxiway edge, the released one judged against the held one.</summary>
public partial class Yaat4226ConvergingTaxiersKeepTheirFloorTests
{
    /// <summary>
    /// Two C172s nose to nose on one straight SFO taxiway edge, each routed along it through the other: the same-edge head-on
    /// holds one, and the one it releases, whose path runs into the held one, is stopped short of it too (both held, an
    /// outline stop on the mover that brings it to rest before its nose reaches the held one's).
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_MoverPathTouchesTheHolder_BothStopShortOfContact()
    {
        if (BuildStraightEdge() is not { } edge)
        {
            return;
        }

        AircraftState a = PlaceOnEdge(edge, ("AAA1", 0.3 * edge.LengthFt, 0.0), towardTo: true);
        AircraftState b = PlaceOnEdge(edge, ("BBB2", 0.7 * edge.LengthFt, 0.0), towardTo: false);
        (AircraftState holder, AircraftState mover) = SameEdgeRoles(a, b);
        double gapFt = GroundOutline.ClearanceBetween(mover, false, holder);

        List<string> log = OnePass(edge.Layout, a, b);

        Assert.Contains(log, line => line.Contains($"[GoerFoul] {mover.Callsign} fouls {holder.Callsign}: both held", StringComparison.Ordinal));
        Assert.True(holder.Ground.SpeedLimit is 0.0, $"the holder is not held: limit {Kts(holder.Ground.SpeedLimit)}");
        Assert.True(log.Any(line => IsOutlineStopOn(line, mover.Callsign)), "the mover was given no outline stop");
        double stopFt = StopDistanceFt(mover);
        output.WriteLine($"mover stops in {stopFt:F1} ft against a {gapFt:F1} ft gap");
        Assert.True(stopFt < gapFt, $"the mover's stop runs {stopFt:F1} ft, into the holder {gapFt:F1} ft ahead");
    }

    /// <summary>
    /// The same edge, the released aircraft 40 ft off the centreline and routed to the far node, so its path closes onto the
    /// centreline and the held one; the held one, on the centreline, passes the mover's outline clear: the roles swap.
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_MoverPathTouchesAHolderWhosePathIsClear_Swaps()
    {
        if (BuildStraightEdge() is not { } edge)
        {
            return;
        }

        AircraftState a = PlaceOnEdge(edge, ("AAA1", 0.2 * edge.LengthFt, SameEdgeOffsetFt), towardTo: true);
        AircraftState b = PlaceOnEdge(edge, ("BBB2", 0.6 * edge.LengthFt, 0.0), towardTo: false);
        (AircraftState holder, AircraftState mover) = SameEdgeRoles(a, b);
        Assert.True(ReferenceEquals(mover, a), $"staging: the order releases {mover.Callsign}, not the offset {a.Callsign}");

        List<string> log = OnePass(edge.Layout, a, b);

        Assert.Contains(log, line => SwapOf(line) is { } s && string.Equals(s.Goer, mover.Callsign, StringComparison.Ordinal));
        Assert.True(mover.Ground.SpeedLimit is 0.0, $"the swapped mover is not held: limit {Kts(mover.Ground.SpeedLimit)}");
        Assert.DoesNotContain(log, line => IsSameEdgeHoldOn(line, holder.Callsign));
    }

    /// <summary>
    /// Nose to nose on the edge, outlines already under the contact floor, each routed through the other: the released one's
    /// path from its next sample still touches the held one, so it is held as well (both held, at 0 kt), never driven further in.
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_ReleasedOneAlreadyTouchingAndPathTouches_IsHeld()
    {
        if (BuildStraightEdge() is not { } edge)
        {
            return;
        }

        AircraftState a = PlaceOnEdge(edge, ("AAA1", 0.4 * edge.LengthFt, 0.0), towardTo: true);
        AircraftState b = PlaceOnEdge(edge, ("BBB2", 0.6 * edge.LengthFt, 0.0), towardTo: false);
        CloseTo(edge, b, a, TouchingGapFt);
        (AircraftState holder, AircraftState mover) = SameEdgeRoles(a, b);

        List<string> log = OnePass(edge.Layout, a, b);

        Assert.Contains(log, line => line.Contains($"[GoerFoul] {mover.Callsign} fouls {holder.Callsign}: both held", StringComparison.Ordinal));
        Assert.True(mover.Ground.SpeedLimit is 0.0, $"the touching mover is let go: limit {Kts(mover.Ground.SpeedLimit)}");
        Assert.True(holder.Ground.SpeedLimit is 0.0, $"the holder is not held: limit {Kts(holder.Ground.SpeedLimit)}");
    }

    /// <summary>
    /// Tail to tail on the edge, outlines under the contact floor, each routed away from the other: the released one's path from
    /// its next sample leads clear of the held one, so it goes (no goer-foul hold on it).
    /// </summary>
    [Fact]
    public void SameEdgeHeadOn_ReleasedOneAlreadyTouchingAndPathLeadsAway_Goes()
    {
        if (BuildStraightEdge() is not { } edge)
        {
            return;
        }

        AircraftState a = PlaceOnEdge(edge, ("AAA1", 0.4 * edge.LengthFt, 0.0), towardTo: false);
        AircraftState b = PlaceOnEdge(edge, ("BBB2", 0.6 * edge.LengthFt, 0.0), towardTo: true);
        CloseTo(edge, b, a, TouchingGapFt);
        (AircraftState holder, AircraftState mover) = SameEdgeRoles(a, b);

        List<string> log = OnePass(edge.Layout, a, b);

        Assert.True(log.Any(line => IsSameEdgeHoldOn(line, holder.Callsign)), "staging: the same-edge head-on held no one");
        Assert.DoesNotContain(log, line => line.Contains($"[GoerFoul] {mover.Callsign} fouls", StringComparison.Ordinal));
        Assert.DoesNotContain(log, line => IsOutlineStopOn(line, mover.Callsign));
    }

    /// <summary>How far off the edge's centreline (ft) the swap test's mover stands.</summary>
    private const double SameEdgeOffsetFt = 40.0;

    /// <summary>The clearance (ft) the touching pairs are staged at: under the 0.5 ft contact floor.</summary>
    private const double TouchingGapFt = 0.2;

    /// <summary>The shortest and longest edge (ft) the same-edge stage takes.</summary>
    private const double SameEdgeMinFt = 250.0;

    private const double SameEdgeMaxFt = 600.0;

    /// <summary>A straight SFO taxiway edge: the ground it is on, the edge's two nodes, its taxiway and its length, feet.</summary>
    private sealed record StraightEdge(SfoGround Ground, GroundEdge Edge, GroundNode From, GroundNode To, double LengthFt)
    {
        public AirportGroundLayout Layout => Ground.Layout;
    }

    /// <summary>The first straight taxiway edge of the SFO layout between <see cref="SameEdgeMinFt"/> and <see cref="SameEdgeMaxFt"/> long.</summary>
    private StraightEdge? BuildStraightEdge()
    {
        if (SfoGroundHarness.Build(output, AutoCrossRunwayMode.Off) is not { } ground)
        {
            return null;
        }

        foreach (GroundEdge edge in ground.Layout.Edges.Where(e => !e.IsRunwayCenterline && !e.IsRunwayCrossingLink && !e.IsRamp))
        {
            double lengthFt = FeetBetween(edge.Nodes[0].Position, edge.Nodes[1].Position);
            var seg = new TaxiRouteSegment { TaxiwayName = edge.TaxiwayName, Edge = edge.Directed(edge.Nodes[0], edge.Nodes[1]) };
            if ((lengthFt >= SameEdgeMinFt) && (lengthFt <= SameEdgeMaxFt) && (PathPrimitiveBuilder.FromSegment(seg) is PathPrimitiveStraight))
            {
                output.WriteLine($"same-edge stage: {edge.TaxiwayName} {edge.Nodes[0].Id}-{edge.Nodes[1].Id}, {lengthFt:F0} ft");
                return new StraightEdge(ground, edge, edge.Nodes[0], edge.Nodes[1], lengthFt);
            }
        }

        Assert.Fail("staging: SFO has no straight taxiway edge for the same-edge stage");
        return null;
    }

    /// <summary>
    /// A C172 taxiing at 5 kt on the edge <paramref name="at"/>'s distance from its from node and lateral offset (ft, to the
    /// right of the from→to line), nose and route along the edge toward its to node or its from node.
    /// </summary>
    private static AircraftState PlaceOnEdge(StraightEdge edge, (string Callsign, double AlongFt, double OffsetFt) at, bool towardTo)
    {
        double bearing = GeoMath.BearingTo(edge.From.Position, edge.To.Position);
        LatLon onLine = GeoMath.ProjectPoint(edge.From.Position, new TrueHeading(bearing), at.AlongFt / GeoMath.FeetPerNm);
        LatLon position = GeoMath.ProjectPoint(onLine, new TrueHeading(bearing + 90.0), at.OffsetFt / GeoMath.FeetPerNm);
        (GroundNode from, GroundNode to) = towardTo ? (edge.From, edge.To) : (edge.To, edge.From);
        var route = new TaxiRoute
        {
            Segments = [new TaxiRouteSegment { TaxiwayName = edge.Edge.TaxiwayName, Edge = edge.Edge.Directed(from, to) }],
            HoldShortPoints = [],
        };
        AircraftState taxier = Placed(
            edge.Layout,
            (at.Callsign, "C172"),
            (position, new TrueHeading(GeoMath.BearingTo(position, to.Position))),
            route
        );
        taxier.IndicatedAirspeed = 5.0;
        taxier.Phases = new PhaseList();
        taxier.Phases.Add(new TaxiingPhase());
        taxier.Phases.CurrentPhase!.Status = PhaseStatus.Active;
        return taxier;
    }

    /// <summary>Slides <paramref name="mover"/> along the edge until its outline is <paramref name="gapFt"/> from <paramref
    /// name="fixedAc"/>'s.</summary>
    private static void CloseTo(StraightEdge edge, AircraftState mover, AircraftState fixedAc, double gapFt)
    {
        double bearing = GeoMath.BearingTo(fixedAc.Position, mover.Position);
        for (int pass = 0; pass < 4; pass++)
        {
            double shortFt = GroundOutline.ClearanceBetween(mover, false, fixedAc) - gapFt;
            mover.Position = GeoMath.ProjectPoint(mover.Position, new TrueHeading(bearing + 180.0), shortFt / GeoMath.FeetPerNm);
        }

        double clearanceFt = GroundOutline.ClearanceBetween(mover, false, fixedAc);
        Assert.True(
            Math.Abs(clearanceFt - gapFt) < 0.05,
            $"staging: {mover.Callsign} on {edge.Edge.TaxiwayName} closed to {clearanceFt:F2} ft of {fixedAc.Callsign}, not {gapFt:F2} ft"
        );
    }

    /// <summary>The same-edge head-on's holder of the pair and the aircraft it releases.</summary>
    private static (AircraftState Holder, AircraftState Mover) SameEdgeRoles(AircraftState a, AircraftState b)
    {
        AircraftState holder = GroundConflictDetector.SameEdgeHeadOnHolder(a, b).Holder;
        return (holder, ReferenceEquals(holder, a) ? b : a);
    }

    /// <summary>How far <paramref name="ac"/>'s speed limit lets it roll before it stops, feet, at its braking rate.</summary>
    private static double StopDistanceFt(AircraftState ac)
    {
        double limitKts = ac.Ground.SpeedLimit ?? double.PositiveInfinity;
        double rateKtsPerSec = ac.Targets.DesiredDecelRate ?? CategoryPerformance.TaxiDecelRate(AircraftCategorization.Categorize(ac.AircraftType));
        return limitKts * (limitKts / rateKtsPerSec) / 2.0 * (GeoMath.FeetPerNm / 3600.0);
    }

    /// <summary>Whether a detector line holds <paramref name="callsign"/> by the same-edge head-on hold.</summary>
    private static bool IsSameEdgeHoldOn(string line, string callsign)
    {
        Match match = LimitLine().Match(line);
        return match.Success
            && string.Equals(match.Groups["ac"].Value, callsign, StringComparison.Ordinal)
            && string.Equals(match.Groups["reason"].Value, "same-edge head-on hold", StringComparison.Ordinal);
    }
}
