using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Data.Airport;

/// <summary>
/// The sidecar <c>helipads</c> list: the layout build makes each parking feature of a listed name a helipad, exactly as a
/// native helipad feature, and a listed name that matches no parking feature changes nothing.
/// </summary>
public class SidecarHelipadTests
{
    [Fact]
    public void ListedParking_IsBuiltAsAHelipad()
    {
        AirportGroundLayout layout = ParseSfo(["d10"]);

        GroundNode? helipad = layout.FindHelipadByName("D10");
        Assert.NotNull(helipad);
        Assert.Equal(GroundNodeType.Helipad, helipad.Type);
        Assert.Null(layout.FindParkingByName("D10"));
    }

    [Fact]
    public void UnlistedMap_SameAsWithoutTheSection()
    {
        AirportGroundLayout without = ParseSfo([]);
        AirportGroundLayout unmatched = ParseSfo(["NOPE"]);

        Assert.Equal(without.Nodes.Count, unmatched.Nodes.Count);
        Assert.Equal(without.Edges.Count, unmatched.Edges.Count);
        Assert.NotNull(unmatched.FindParkingByName("D10"));
    }

    private static AirportGroundLayout ParseSfo(IReadOnlyList<string> helipads) =>
        GeoJsonParser.Parse(
            "SFO",
            File.ReadAllText(Path.Combine("TestData", "sfo.geojson")),
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: helipads)
        );
}
