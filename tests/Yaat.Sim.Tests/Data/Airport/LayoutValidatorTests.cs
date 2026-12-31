using System.Text.Json;
using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Data.Airport;

/// <summary>
/// <see cref="LayoutValidator"/> on real committed layouts, built as LayoutInspector's <c>--validate</c> builds them (standard
/// fillets, the airport's sidecar inputs, no tower-cab videomap, the airport code for runway widths), reports exactly the
/// warnings captured in <c>TestData/LayoutValidator/&lt;id&gt;.validate.json</c>: same count, codes, messages and origins, in order.
/// </summary>
public class LayoutValidatorTests
{
    private static readonly JsonSerializerOptions FixtureJson = new() { PropertyNameCaseInsensitive = true };

    [Theory]
    [InlineData("OAK")]
    [InlineData("SFO")]
    public void Validate_RealLayout_MatchesGoldenWarnings(string airportId)
    {
        TestVnasData.EnsureInitialized();
        string geoJson = File.ReadAllText(Path.Combine("TestData", $"{airportId.ToLowerInvariant()}.geojson"));
        AirportGroundLayout layout = GeoJsonParser.Parse(airportId, geoJson, airportId, TestLayoutInputs.For(airportId, null), FilletMode.Standard);

        List<ValidationWarning> actual = new LayoutValidator(layout).Validate();

        string fixture = File.ReadAllText(Path.Combine("TestData", "LayoutValidator", $"{airportId.ToLowerInvariant()}.validate.json"));
        List<ValidationWarning> expected = JsonSerializer.Deserialize<List<ValidationWarning>>(fixture, FixtureJson)!;
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Validate_BrokenEdges_CarryTheirTaxiwayName()
    {
        AirportGroundLayout layout = Layout([Node(1, 37.70), Node(2, 37.71)]);
        layout.Edges.Add(Edge("B7", Node(1, 37.70), Node(3, 37.72)));
        layout.Edges.Add(Edge("C", Node(1, 37.70), Node(2, 37.75)));
        layout.Edges.Add(Edge("D", Node(2, 37.71), Node(2, 37.71)));

        List<ValidationWarning> warnings = new LayoutValidator(layout).Validate();

        Assert.Equal("B7", Assert.Single(warnings, w => w.Code == "edge-missing-node").TaxiwayName);
        Assert.Equal("C", Assert.Single(warnings, w => w.Code == "edge-stale-node-ref").TaxiwayName);
        Assert.Equal("D", Assert.Single(warnings, w => w.Code == "self-loop-edge").TaxiwayName);
    }

    [Fact]
    public void Validate_BadArcs_CarryTheirNameAndWholeValues()
    {
        GroundNode from = Node(1, 37.70);
        GroundNode to = Node(2, 37.71);
        AirportGroundLayout layout = Layout([from, to]);
        layout.Arcs.Add(Arc("B7", from, to));
        layout.Arcs.Add(Arc("E", from, Node(3, 37.72)));
        layout.Arcs.Add(Arc("F", to, to));

        List<ValidationWarning> warnings = new LayoutValidator(layout).Validate();

        ValidationWarning tight = Assert.Single(warnings, w => (w.Code == "arc-degenerate-radius") && (w.TaxiwayName == "B7"));
        Assert.Equal((88, 3), (tight.AngleDeg!.Value, tight.RadiusFt!.Value));
        ValidationWarning askew = Assert.Single(warnings, w => (w.Code == "arc-tangent-misaligned") && (w.TaxiwayName == "B7"));
        Assert.Equal(45, askew.AngleDeg);
        Assert.Equal("E", Assert.Single(warnings, w => w.Code == "arc-missing-node").TaxiwayName);
        Assert.Equal("F", Assert.Single(warnings, w => w.Code == "self-loop-arc").TaxiwayName);
    }

    [Fact]
    public void Validate_ASecondComponent_CarriesItsNamesAndNodeCount()
    {
        GroundNode[] nodes = [Node(1, 37.70), Node(2, 37.71), Node(3, 37.72), Node(4, 37.73), Node(5, 37.74)];
        AirportGroundLayout layout = Layout(nodes);
        layout.Edges.Add(Edge("A", nodes[0], nodes[1]));
        layout.Edges.Add(Edge("A", nodes[1], nodes[2]));
        layout.Edges.Add(Edge("C", nodes[3], nodes[4]));
        layout.RebuildAdjacencyLists();

        ValidationWarning island = Assert.Single(new LayoutValidator(layout).Validate(), w => w.Code == "disconnected-subgraph");

        Assert.Equal(["C"], island.TaxiwayNames!);
        Assert.Equal(2, island.NodeCount);
    }

    private static GroundNode Node(int id, double lat) =>
        new()
        {
            Id = id,
            Position = new LatLon(lat, -122.2),
            Type = GroundNodeType.TaxiwayIntersection,
        };

    private static AirportGroundLayout Layout(GroundNode[] nodes) => new() { AirportId = "OAK", Nodes = nodes.ToDictionary(node => node.Id) };

    private static GroundEdge Edge(string name, GroundNode from, GroundNode to) =>
        new()
        {
            Nodes = [from, to],
            TaxiwayName = name,
            DistanceNm = 0.1,
        };

    // Due north from node to node with the tangents on the line, so a construction bearing of 045 is 45 degrees out.
    private static GroundArc Arc(string name, GroundNode from, GroundNode to) =>
        new()
        {
            Nodes = [from, to],
            TaxiwayNames = [name],
            P1Lat = from.Position.Lat + ((to.Position.Lat - from.Position.Lat) / 3),
            P1Lon = from.Position.Lon,
            P2Lat = from.Position.Lat + (2 * (to.Position.Lat - from.Position.Lat) / 3),
            P2Lon = to.Position.Lon,
            MinRadiusOfCurvatureFt = 3.4,
            TurnAngleDeg = 87.6,
            DistanceNm = 0.1,
            EdgeBearingAtNode0Deg = 45,
        };
}
