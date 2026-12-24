using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests.Data.Airport;

/// <summary>
/// The layout build puts a node where two runway centrelines cross and holding positions on each runway short of the other
/// (<see cref="GroundNode.EdgeOfRunway"/>): at the protected runway's standoff; where two crossings' inner bars would cross,
/// a merged bar stands at each outer position, one node per protected runway.
/// </summary>
public class RunwayEdgeHoldBarTests
{
    private const string NewNodeOrigin = "RunwayEdgeHold";

    public RunwayEdgeHoldBarTests() => TestVnasData.EnsureInitialized();

    private static AirportGroundLayout Layout(string airportId) =>
        Assert.IsType<AirportGroundLayout>(new TestAirportGroundData().GetLayout(airportId));

    private static GroundRunway Runway(AirportGroundLayout layout, string end) => layout.Runways.First(r => r.Id.Contains(end));

    private static RunwayRectangle Rect(GroundRunway runway) => RunwayCrossingDetector.BuildRunwayRectangle(runway);

    private static double StandoffFt(GroundRunway runway) => Rect(runway).HoldShortNm * GeoMath.FeetPerNm;

    private static double CrossFt(GroundRunway runway, LatLon point)
    {
        RunwayRectangle rect = Rect(runway);
        return Math.Abs(GeoMath.SignedCrossTrackDistanceNm(point, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading)) * GeoMath.FeetPerNm;
    }

    private static double AlongFt(GroundRunway runway, LatLon point)
    {
        RunwayRectangle rect = Rect(runway);
        return GeoMath.AlongTrackDistanceNm(point, new LatLon(rect.RefLat, rect.RefLon), rect.TrueHeading) * GeoMath.FeetPerNm;
    }

    /// <summary>The acute angle (deg) between the two runways' centrelines.</summary>
    private static double ThetaDeg(GroundRunway a, GroundRunway b)
    {
        double diff = GeoMath.AbsBearingDifference(Rect(a).TrueHeading.Degrees, Rect(b).TrueHeading.Degrees);
        return Math.Min(diff, 180.0 - diff);
    }

    /// <summary>The centreline standoff D of a bar on <paramref name="held"/> protecting <paramref name="protectedRunway"/>.</summary>
    private static double DFt(GroundRunway held, GroundRunway protectedRunway) =>
        StandoffFt(protectedRunway) + (held.WidthFt / 2.0 * Math.Abs(Math.Cos(ThetaDeg(held, protectedRunway) * Math.PI / 180.0)));

    /// <summary>
    /// Where the two straight centrelines cross, feet along <paramref name="held"/>: from the crossing node, which may be a reused
    /// centreline node up to the coincidence threshold off the geometric intersection.
    /// </summary>
    private static double IntersectionAlongFt(GroundRunway held, GroundRunway protectedRunway, GroundNode crossing)
    {
        RunwayRectangle rect = Rect(protectedRunway);
        var reference = new LatLon(rect.RefLat, rect.RefLon);
        double SignedFt(LatLon point) => GeoMath.SignedCrossTrackDistanceNm(point, reference, rect.TrueHeading) * GeoMath.FeetPerNm;
        LatLon ahead = GeoMath.ProjectPoint(crossing.Position, Rect(held).TrueHeading, 100.0 / GeoMath.FeetPerNm);
        double slope = (SignedFt(ahead) - SignedFt(crossing.Position)) / 100.0;
        return AlongFt(held, crossing.Position) - (SignedFt(crossing.Position) / slope);
    }

    private static bool OnCentreline(GroundNode node, GroundRunway runway) =>
        node.Edges.Any(e => e.IsRunwayCenterline && string.Equals(e.TaxiwayName, $"RWY{runway.Id}", StringComparison.Ordinal));

    private static GroundNode[] CrossingNodes(AirportGroundLayout layout, GroundRunway a, GroundRunway b) =>
        [.. layout.Nodes.Values.Where(n => OnCentreline(n, a) && OnCentreline(n, b))];

    private static GroundNode[] EdgeBars(AirportGroundLayout layout, GroundRunway held, GroundRunway protectedRunway) =>
        [
            .. layout.Nodes.Values.Where(n =>
                (n.Type == GroundNodeType.RunwayHoldShort)
                && (n.EdgeOfRunway is { } on)
                && on.Equals(held.Id)
                && (n.RunwayId is { } protects)
                && protects.Equals(protectedRunway.Id)
            ),
        ];

    private static GroundNode[] AllEdgeBars(AirportGroundLayout layout) => [.. layout.Nodes.Values.Where(n => n.EdgeOfRunway is not null)];

    /// <summary>The sides of a bar's painted marking, either way square to its axis toward the protected runway.</summary>
    private static readonly double[] CornerSidesDeg = [-90.0, 90.0];

    /// <summary>
    /// Each painted corner of an edge bar (<see cref="RunwayHoldBars.MarkingGeometry"/>) that lies inside the standoff S of a runway
    /// other than the one it is painted on: the runway it protects or any third runway. A bar whose protected runway has no navdata
    /// runway is not measured.
    /// </summary>
    private static IEnumerable<string> EdgeBarCornersInsideAStandoff(AirportGroundLayout layout)
    {
        foreach (GroundNode bar in AllEdgeBars(layout))
        {
            GroundRunway? protectedRunway = layout.Runways.FirstOrDefault(r => r.Id.Equals(bar.RunwayId));
            if ((protectedRunway is null) || (NavigationDatabase.Instance.GetRunway(layout.AirportId, protectedRunway.Id.End1) is not { } info))
            {
                continue;
            }

            (double towardDeg, double halfWidthFt) = RunwayHoldBars.MarkingGeometry(layout, info, bar);
            foreach (double sideDeg in CornerSidesDeg)
            {
                LatLon corner = GeoMath.ProjectPoint(bar.Position, new TrueHeading(towardDeg + sideDeg), halfWidthFt / GeoMath.FeetPerNm);
                foreach (GroundRunway other in layout.Runways.Where(r => !r.Id.Equals(bar.EdgeOfRunway)))
                {
                    double alongFt = AlongFt(other, corner);
                    if ((alongFt < 0.0) || (alongFt > Rect(other).LengthNm * GeoMath.FeetPerNm))
                    {
                        continue;
                    }

                    double crossFt = CrossFt(other, corner);
                    if (crossFt < StandoffFt(other) - 0.5)
                    {
                        yield return $"{layout.AirportId} bar #{bar.Id} on {bar.EdgeOfRunway} for {bar.RunwayId}: a corner is {crossFt:F1} ft from "
                            + $"{other.Id}, inside its S {StandoffFt(other):F1}";
                    }
                }
            }
        }
    }

    /// <summary>Asserts no painted corner of an edge bar lies inside the standoff S of a runway other than the one it is painted on.</summary>
    private static void AssertNoEdgeBarInsideAnotherRunwaysStandoff(AirportGroundLayout layout)
    {
        List<string> inside = [.. EdgeBarCornersInsideAStandoff(layout)];
        Assert.True(inside.Count == 0, string.Join("; ", inside));
    }

    /// <summary>
    /// On every committed layout with a runway crossing, both painted corners of every runway-edge bar lie at or beyond the S of
    /// the runway it protects and of every third runway: no part of a bar is inside a protected runway's standoff.
    /// </summary>
    [Fact]
    public void EveryCommittedLayout_NoEdgeBarCornerInsideARunwaysStandoff()
    {
        var inside = new List<string>();
        var airports = new SortedSet<string>(StringComparer.Ordinal);
        int bars = 0;
        foreach (string path in Directory.EnumerateFiles("TestData", "*.geojson").Order(StringComparer.Ordinal))
        {
            if (new TestAirportGroundData().GetLayout(Path.GetFileNameWithoutExtension(path)) is not { } layout)
            {
                continue;
            }

            bars += AllEdgeBars(layout).Length;
            List<string> found = [.. EdgeBarCornersInsideAStandoff(layout)];
            if (found.Count > 0)
            {
                airports.Add(Path.GetFileNameWithoutExtension(path));
                inside.AddRange(found);
            }
        }

        Assert.True(bars > 0, "no committed layout has a runway-edge bar");
        Assert.True(
            inside.Count == 0,
            $"{inside.Count} bar corners inside a standoff at {string.Join(", ", airports)}: {string.Join("; ", inside.Take(40))}"
        );
    }

    /// <summary>The cross-track distances (ft) of <paramref name="bars"/> from <paramref name="runway"/>, for a failure message.</summary>
    private static string CrossFts(GroundNode[] bars, GroundRunway runway) =>
        string.Join(", ", bars.Select(b => CrossFt(runway, b.Position).ToString("F2", System.Globalization.CultureInfo.InvariantCulture)));

    public static TheoryData<string, string> SfoCrossings =>
        new()
        {
            { "28R", "1R" },
            { "28R", "1L" },
            { "28L", "1R" },
            { "28L", "1L" },
        };

    [Theory]
    [MemberData(nameof(SfoCrossings))]
    public void Ksfo_EveryRunwayCrossing_HasOneNodeOnBothCentrelines(string a, string b)
    {
        AirportGroundLayout layout = Layout("SFO");
        Assert.Single(CrossingNodes(layout, Runway(layout, a), Runway(layout, b)));
    }

    [Theory]
    [MemberData(nameof(SfoCrossings))]
    public void Ksfo_EachCrossing_HasFourEdgeBarsAtTheStandoff(string a, string b)
    {
        AirportGroundLayout layout = Layout("SFO");
        GroundRunway first = Runway(layout, a);
        GroundRunway second = Runway(layout, b);
        GroundNode crossing = Assert.Single(CrossingNodes(layout, first, second));

        foreach ((GroundRunway held, GroundRunway protectedRunway) in new[] { (first, second), (second, first) })
        {
            GroundNode[] bars = EdgeBars(layout, held, protectedRunway);
            Assert.Equal(2, bars.Length);
            double xAlongFt = AlongFt(held, crossing.Position);
            Assert.Single(bars, bar => AlongFt(held, bar.Position) < xAlongFt);
            foreach (GroundNode bar in bars)
            {
                double crossFt = CrossFt(protectedRunway, bar.Position);
                Assert.True(
                    Math.Abs(crossFt - DFt(held, protectedRunway)) <= 1.0,
                    $"bar #{bar.Id} on {held.Id} is {crossFt:F2} ft from {protectedRunway.Id}, D {DFt(held, protectedRunway):F2}, "
                        + $"θ {ThetaDeg(held, protectedRunway):F3}, along {AlongFt(held, bar.Position) - xAlongFt:F2}, "
                        + $"X off {CrossFt(protectedRunway, crossing.Position):F2}, X origin {crossing.Origin}, "
                        + $"others {CrossFts(bars, protectedRunway)}"
                );
                Assert.InRange(DFt(held, protectedRunway), StandoffFt(protectedRunway) - 1.0, StandoffFt(protectedRunway) + 1.0);
            }
        }
    }

    [Fact]
    public void Ksfo_TheNewNodes_TakeIdsAfterEveryExistingNode()
    {
        AirportGroundLayout layout = Layout("SFO");
        GroundNode[] added =
        [
            .. layout.Nodes.Values.Where(n =>
                (n.EdgeOfRunway is not null) || (n.Origin?.StartsWith(NewNodeOrigin, StringComparison.Ordinal) ?? false)
            ),
        ];
        Assert.NotEmpty(added);
        Assert.Contains(added, n => n.EdgeOfRunway is null);

        int firstAdded = added.Min(n => n.Id);
        Assert.All(layout.Nodes.Values.Except(added), n => Assert.True(n.Id < firstAdded, $"existing node #{n.Id} follows new node #{firstAdded}"));
    }

    [Fact]
    public void Koak_NoRunwayCrossing_NoEdgeBarsAndNoNewNodes()
    {
        AirportGroundLayout layout = Layout("OAK");
        Assert.Empty(AllEdgeBars(layout));
        Assert.DoesNotContain(layout.Nodes.Values, n => n.Origin?.StartsWith(NewNodeOrigin, StringComparison.Ordinal) ?? false);
    }

    [Fact]
    public void Dca_SkewedCrossing_BarAlongTheHeldRunwayAtDOverSinTheta()
    {
        AirportGroundLayout layout = Layout("DCA");
        int atNominal = 0;
        foreach (GroundNode bar in AllEdgeBars(layout))
        {
            GroundRunway held = layout.Runways.First(r => r.Id.Equals(bar.EdgeOfRunway));
            GroundRunway protectedRunway = layout.Runways.First(r => r.Id.Equals(bar.RunwayId));
            double thetaDeg = ThetaDeg(held, protectedRunway);
            if (Math.Abs(Math.Cos(thetaDeg * Math.PI / 180.0)) < 0.2)
            {
                continue;
            }

            GroundNode crossing = Assert.Single(CrossingNodes(layout, held, protectedRunway));
            double alongFt = Math.Abs(AlongFt(held, bar.Position) - IntersectionAlongFt(held, protectedRunway, crossing));
            double expectedFt = DFt(held, protectedRunway) / Math.Sin(thetaDeg * Math.PI / 180.0);
            Assert.True(alongFt <= expectedFt + 2.0, $"DCA bar #{bar.Id} is {alongFt:F1} ft along {held.Id}, past D / sin θ = {expectedFt:F1}");
            if (Math.Abs(alongFt - expectedFt) <= 2.0)
            {
                atNominal++;
            }
        }

        Assert.True(atNominal > 0, "no skewed DCA edge bar sits at D / sin θ along its held runway");
    }

    [Fact]
    public void Mia_BarPastTheHeldRunwaysEnd_IsNotBuilt()
    {
        AirportGroundLayout layout = Layout("MIA");
        Assert.Single(EdgeBars(layout, Runway(layout, "12"), Runway(layout, "27")));
        foreach (GroundNode bar in AllEdgeBars(layout))
        {
            GroundRunway held = layout.Runways.First(r => r.Id.Equals(bar.EdgeOfRunway));
            Assert.InRange(AlongFt(held, bar.Position), 0.0, Rect(held).LengthNm * GeoMath.FeetPerNm);
        }
    }

    [Fact]
    public void Pwk_InnerBarsThatWouldCross_AreMergedIntoTwoNodeOuterBars()
    {
        AirportGroundLayout layout = Layout("PWK");
        Assert.NotEmpty(AllEdgeBars(layout));
        AssertNoEdgeBarInsideAnotherRunwaysStandoff(layout);

        int pairs = 0;
        foreach (IGrouping<RunwayIdentifier?, GroundNode> onHeld in AllEdgeBars(layout).GroupBy(n => n.EdgeOfRunway))
        {
            GroundNode[] bars = [.. onHeld];
            foreach (GroundNode bar in bars)
            {
                GroundNode[] near = [.. bars.Where(o => (o != bar) && (GeoMath.DistanceNm(o.Position, bar.Position) * GeoMath.FeetPerNm < 10.0))];
                foreach (GroundNode other in near)
                {
                    Assert.InRange(GeoMath.DistanceNm(other.Position, bar.Position) * GeoMath.FeetPerNm, 2.5, 3.5);
                    Assert.NotEqual(bar.RunwayId, other.RunwayId);
                    pairs++;
                }
            }
        }

        Assert.True(pairs > 0, "no PWK merged bar holds two nodes");
    }

    /// <summary>
    /// HNL 8L between its 4L and 4R crossings, where the two inner bars at D would cross: both are dropped and the crossings
    /// merge into a bar at each outer position; no painted corner lies inside another runway's S.
    /// </summary>
    [Fact]
    public void Hnl_InnerBarsThatWouldCross_AreMerged_NoneInsideAnotherRunwaysS()
    {
        AirportGroundLayout layout = Layout("HNL");
        GroundRunway held = Runway(layout, "8L");
        GroundRunway left = Runway(layout, "4L");
        GroundRunway right = Runway(layout, "4R");
        double leftFt = AlongFt(held, Assert.Single(CrossingNodes(layout, held, left)).Position);
        double rightFt = AlongFt(held, Assert.Single(CrossingNodes(layout, held, right)).Position);
        (double lowFt, double highFt) = (Math.Min(leftFt, rightFt), Math.Max(leftFt, rightFt));

        bool Between(GroundNode bar) => (AlongFt(held, bar.Position) > lowFt) && (AlongFt(held, bar.Position) < highFt);
        Assert.DoesNotContain(EdgeBars(layout, held, left), Between);
        Assert.DoesNotContain(EdgeBars(layout, held, right), Between);
        Assert.NotEmpty(EdgeBars(layout, held, left));
        Assert.NotEmpty(EdgeBars(layout, held, right));
        AssertNoEdgeBarInsideAnotherRunwaysStandoff(layout);
    }

    [Fact]
    public void Ksfo_EdgeBar_HoldBarAxisIsPerpendicularToTheHeldRunway_WithItsHalfWidth()
    {
        AirportGroundLayout layout = Layout("SFO");
        GroundRunway held = Runway(layout, "1L");
        GroundRunway protectedRunway = Runway(layout, "28R");
        GroundNode bar = EdgeBars(layout, held, protectedRunway).OrderBy(n => n.Id).First();
        RunwayInfo runway = Assert.IsType<RunwayInfo>(NavigationDatabase.Instance.GetRunway("SFO", "28R"));

        (double towardDeg, double halfWidthFt) = RunwayHoldBars.MarkingGeometry(layout, runway, bar);
        double diff = GeoMath.AbsBearingDifference(towardDeg, Rect(held).TrueHeading.Degrees);
        Assert.InRange(Math.Min(diff, 180.0 - diff), 0.0, 0.5);
        Assert.Equal(held.WidthFt / 2.0, halfWidthFt, 3);
        LatLon ahead = GeoMath.ProjectPoint(bar.Position, new TrueHeading(towardDeg), 10.0 / GeoMath.FeetPerNm);
        Assert.True(RunwayHoldBars.CentrelineFt(runway, ahead) < RunwayHoldBars.CentrelineFt(runway, bar.Position), "the axis points away from 28R");
    }
}
