using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Pathfinding;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests.Pathfinding;

/// <summary>
/// Routes over the runway x runway crossing nodes and the runway-edge bars on the SFO layout: a route taxis along no runway the
/// clearance does not name, however short the centreline edges between the crossing nodes.
/// </summary>
public class RunwayCrossingNodeRoutingTests(ITestOutputHelper output)
{
    /// <summary>The longest run (nm) along a runway the clearance does not name that a route may keep: a crossing's length.</summary>
    private const double MaxUnclearedRunNm = 0.15;

    private static AirportGroundLayout Sfo()
    {
        TestVnasData.EnsureInitialized();
        return new TestAirportGroundData().GetLayout("SFO") ?? throw new Xunit.Sdk.XunitException("no SFO layout");
    }

    private static RunwayInfo Sfo28R() => NavigationDatabase.Instance.GetRunway("SFO", "28R") ?? throw new Xunit.Sdk.XunitException("no SFO 28R");

    private static bool OnCentreline(GroundNode node, string runway) => node.Edges.Any(e => e.IsRunwayCenterline && e.MatchesRunway(runway));

    /// <summary>The node where the 28R and 1L centrelines cross.</summary>
    private static GroundNode Crossing28R1L(AirportGroundLayout layout) =>
        Assert.Single(layout.Nodes.Values, n => OnCentreline(n, "28R") && OnCentreline(n, "1L"));

    private TaxiRoute? Resolve(AirportGroundLayout layout, GroundNode start, List<string> path, double headingTrue, out PathfindingFailure? failure)
    {
        TaxiRoute? route = TaxiPathfinder.ResolveExplicitPathDetailed(
            layout,
            start.Id,
            path,
            out failure,
            new ExplicitPathOptions
            {
                StartPose = null,
                OccupiedTaxiway = null,
                ImpliedLeadTaxiway = null,
                AircraftLengthFt = 100,
                StartHeadingTrue = headingTrue,
            },
            AircraftCategory.Jet,
            WakeTurbulenceData.WakeClass.Large
        );
        output.WriteLine($"{string.Join(" ", path)} from #{start.Id}: {route?.ToSummary() ?? failure?.HumanMessage}");
        return route;
    }

    /// <summary>The longest consecutive run (nm) of <paramref name="route"/> along <paramref name="runway"/>'s centreline.</summary>
    private static double LongestRunNm(TaxiRoute route, string runway)
    {
        double longestNm = 0.0;
        double runNm = 0.0;
        foreach (TaxiRouteSegment segment in route.Segments)
        {
            IGroundEdge edge = segment.Edge.Edge;
            runNm = (edge.IsRunwayCenterline && edge.MatchesRunway(runway)) ? runNm + edge.DistanceNm : 0.0;
            longestNm = Math.Max(longestNm, runNm);
        }

        return longestNm;
    }

    [Fact]
    public void TaxiL_FromThe28RBarFor1R_TaxisOnNoRunwayTheClearanceDoesNotName()
    {
        AirportGroundLayout layout = Sfo();
        RunwayInfo runway = Sfo28R();
        LatLon threshold = LandingThreshold.Resolve(runway, layout);
        GroundNode bar =
            layout
                .Nodes.Values.Where(n =>
                    (n.EdgeOfRunway is { } paintedOn)
                    && paintedOn.Overlaps(RunwayIdentifier.Parse("28R"))
                    && (n.RunwayId is { } protects)
                    && protects.Overlaps(RunwayIdentifier.Parse("1R"))
                )
                .MinBy(n => GeoMath.AlongTrackDistanceNm(n.Position, threshold, runway.TrueHeading))
            ?? throw new Xunit.Sdk.XunitException("no 28R edge bar for 1R");

        TaxiRoute? route = Resolve(layout, bar, ["L"], runway.TrueHeading.Degrees, out _);
        Assert.NotNull(route);

        List<string> unnamed =
        [
            .. route
                .Segments.Select(s => s.Edge.Edge)
                .Where(e => e.IsRunwayCenterline && !e.MatchesRunway("28R"))
                .Select(e => e.TaxiwayName)
                .Distinct(),
        ];
        Assert.True(unnamed.Count == 0, $"TAXI L taxis along {string.Join(", ", unnamed)}, which it does not name");
    }

    /// <summary>
    /// <c>TAXI 28L</c> from taxiway C beside its 1L junction, north of 28R, heading west: the shortest bridge onto 28L runs down
    /// 1L across 28R, through its edge bars and crossing node, far past a crossing's length along a runway the clearance does not
    /// name, so the route is refused or goes another way; the run is summed along 1L, not judged edge by edge.
    /// </summary>
    [Fact]
    public void Taxi28L_FromCBeside1L_DoesNotRunAlong1LAcross28R()
    {
        AirportGroundLayout layout = Sfo();
        RunwayInfo runway = Sfo28R();
        GroundNode crossing = Crossing28R1L(layout);
        GroundNode junction =
            layout
                .Nodes.Values.Where(n => OnCentreline(n, "1L") && n.Edges.Any(e => string.Equals(e.TaxiwayName, "C", StringComparison.Ordinal)))
                .MinBy(n => GeoMath.DistanceNm(n.Position, crossing.Position))
            ?? throw new Xunit.Sdk.XunitException("no C x 1L junction");
        double eastDeg = (runway.TrueHeading.Degrees + 180.0) % 360.0;
        GroundNode start =
            junction
                .Edges.Where(e => string.Equals(e.TaxiwayName, "C", StringComparison.Ordinal))
                .Select(e => e.OtherNode(junction))
                .MinBy(n => GeoMath.AbsBearingDifference(GeoMath.BearingTo(junction.Position, n.Position), eastDeg))
            ?? throw new Xunit.Sdk.XunitException("no C node east of the 1L junction");

        TaxiRoute? route = Resolve(layout, start, ["28L"], GeoMath.BearingTo(start.Position, junction.Position), out PathfindingFailure? failure);
        if (route is null)
        {
            Assert.NotNull(failure);
            Assert.Contains("it is unreachable without crossing a runway", failure.HumanMessage);
            return;
        }

        double runNm = LongestRunNm(route, "1L");
        Assert.True(runNm <= MaxUnclearedRunNm, $"TAXI 28L runs {runNm:F3} nm along 1L, which it does not name: {route.ToSummary()}");
    }

    /// <summary>
    /// <c>TAXI E</c> (taxiways only) from the node where 28R crosses 1L, heading along 28R: the aircraft stands on 28R, not on
    /// 1L, so only 28R is its start runway and the route never runs along 1L.
    /// </summary>
    [Fact]
    public void TaxiE_FromThe28RCrossingOf1L_NeverRunsAlong1L()
    {
        AirportGroundLayout layout = Sfo();
        GroundNode crossing = Crossing28R1L(layout);

        TaxiRoute? route = Resolve(layout, crossing, ["E"], Sfo28R().TrueHeading.Degrees, out _);
        Assert.NotNull(route);
        Assert.DoesNotContain(route.Segments, s => s.Edge.Edge.IsRunwayCenterline && s.Edge.Edge.MatchesRunway("1L"));
    }
}
