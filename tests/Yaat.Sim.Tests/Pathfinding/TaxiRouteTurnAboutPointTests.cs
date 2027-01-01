using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Pathfinding;

/// <summary>
/// Which nodes of a route count as a point it turns about at (<see cref="TaxiRoute.IsTurnAboutPoint"/>), on real KOAK's taxiway G past
/// 28R's hold line: only a point off the graph the route comes straight back from.
/// </summary>
public class TaxiRouteTurnAboutPointTests
{
    /// <summary>A bar of 28R on G, two nodes it has a G edge to, and a point off the graph 20 ft from the first toward the bar.</summary>
    private sealed record Site(GroundNode Bar, GroundNode First, GroundNode Second, GroundNode Virtual);

    private static Site? OnG()
    {
        if (new TestAirportGroundData().GetLayout("OAK") is not { } layout)
        {
            return null;
        }

        GroundNode bar = TestLayoutNodes.RunwayHoldShortsOnTaxiway(layout, "28R", "G")[0];
        GroundNode[] ends = [.. bar.Edges.Where(edge => edge.MatchesTaxiway("G")).Select(edge => edge.OtherNode(bar)).Distinct()];
        Assert.True(ends.Length >= 2, "G does not run on both sides of the bar");
        LatLon point = GeoMath.ProjectPoint(
            ends[0].Position,
            new TrueHeading(GeoMath.BearingTo(ends[0].Position, bar.Position)),
            20.0 / GeoMath.FeetPerNm
        );
        return new Site(bar, ends[0], ends[1], VirtualNode.Create(point.Lat, point.Lon));
    }

    /// <summary>The route through <paramref name="nodes"/> in order.</summary>
    private static TaxiRoute Through(params GroundNode[] nodes) =>
        new() { Segments = [.. nodes.Zip(nodes.Skip(1), (from, to) => VirtualNode.CreateSegment(from, to, "G"))], HoldShortPoints = [] };

    [Fact]
    public void OutToAVirtualNodeAndStraightBack_IsATurnAboutPoint()
    {
        if (OnG() is not { } site)
        {
            return;
        }

        Assert.True(Through(site.First, site.Virtual, site.First).IsTurnAboutPoint(site.Virtual.Id));
        Assert.True(Through(site.Bar, site.First, site.Virtual, site.First, site.Bar).IsTurnAboutPoint(site.Virtual.Id));
    }

    [Fact]
    public void VirtualNodeTheRouteEndsOrStartsAt_IsNone()
    {
        if (OnG() is not { } site)
        {
            return;
        }

        Assert.False(Through(site.First, site.Virtual).IsTurnAboutPoint(site.Virtual.Id));
        Assert.False(Through(site.Virtual, site.First).IsTurnAboutPoint(site.Virtual.Id));
    }

    [Fact]
    public void VirtualNodeTheRoutePassesThrough_IsNone()
    {
        if (OnG() is not { } site)
        {
            return;
        }

        Assert.False(Through(site.First, site.Virtual, site.Bar).IsTurnAboutPoint(site.Virtual.Id));
    }

    [Fact]
    public void LayoutNodeTheRouteReversesOverOrMeetsTwice_IsNone()
    {
        if (OnG() is not { } site)
        {
            return;
        }

        Assert.False(Through(site.First, site.Bar, site.First).IsTurnAboutPoint(site.Bar.Id));
        TaxiRoute metTwice = Through(site.Bar, site.First, site.Virtual, site.First, site.Bar, site.Second);
        Assert.False(metTwice.IsTurnAboutPoint(site.First.Id));
        Assert.False(metTwice.IsTurnAboutPoint(site.Bar.Id));
    }

    [Fact]
    public void VirtualNodeNotOnTheRoute_IsNone()
    {
        if (OnG() is not { } site)
        {
            return;
        }

        Assert.False(Through(site.First, site.Bar).IsTurnAboutPoint(site.Virtual.Id));
        Assert.False(new TaxiRoute { Segments = [], HoldShortPoints = [] }.IsTurnAboutPoint(site.Virtual.Id));
    }
}
