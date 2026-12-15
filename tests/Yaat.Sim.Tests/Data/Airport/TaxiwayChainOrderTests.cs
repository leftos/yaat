using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Data.Airport;

/// <summary>
/// The order of a taxiway's node chain: crossing nodes sit between the two vertices of the segment they cross, in travel order,
/// so the edges built from the chain follow the drawn line and never run back over a junction.
/// </summary>
public partial class TaxiwayChainOrderTests
{
    private const double OnEdgeFt = 5.0;
    private const double ClearOfEndsFt = 20.0;
    private const double SnapAllowanceFtPerNode = 20.0;

    /// <summary>Left out of the length check: the vNAS map draws this line through a coordinate far off the field.</summary>
    private static readonly (string MapFile, string Taxiway) OffFieldLine = ("CMH.geojson", "C8");

    private static readonly JsonDocumentOptions LenientJson = new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip };

    /// <summary>Every committed airport map, by file name.</summary>
    public static TheoryData<string> AirportMaps()
    {
        var maps = new TheoryData<string>();
        foreach (string path in Directory.EnumerateFiles("TestData", "*.geojson").Order(StringComparer.Ordinal))
        {
            maps.Add(Path.GetFileName(path));
        }

        return maps;
    }

    [Fact]
    public void MDW_E3_NoEdgeRunsThroughAnotherE3Node()
    {
        string geoJson = File.ReadAllText(Path.Combine("TestData", "MDW.geojson"));
        AirportGroundLayout layout = GeoJsonParser.Parse("MDW", geoJson, "MDW", TestLayoutInputs.For("MDW", videoMap: null), FilletMode.None);
        List<GroundEdge> edges = [.. layout.Edges.Where(e => e.MatchesTaxiway("E3") && !e.IsRamp && !e.IsRunwayCenterline)];
        List<GroundNode> nodes = [.. edges.SelectMany(e => e.Nodes).DistinctBy(n => n.Id)];

        Assert.NotEmpty(edges);
        List<string> skipped =
        [
            .. from edge in edges
            from node in nodes
            where RunsThrough(edge, node)
            select $"edge {edge.Nodes[0].Id}-{edge.Nodes[1].Id} runs through node {node.Id}",
        ];
        Assert.True(skipped.Count == 0, string.Join(Environment.NewLine, skipped));
    }

    [Theory]
    [MemberData(nameof(AirportMaps))]
    public void ChainIsNoLongerThanItsDrawnLine(string mapFile)
    {
        (List<GeoJsonParser.TaxiwayFeature> features, List<SpotPoint> spots) = ReadMap(mapFile);
        List<List<LatLon>> drawnLines = [.. features.Select(f => f.Coords.Select(c => new LatLon(c.Lat, c.Lon)).ToList())];

        (List<ProcessedTaxiway> chains, AirportGroundLayout layout) = BuildChains(features, spots);

        var tooLong = new List<string>();
        foreach ((int index, ProcessedTaxiway chain) in chains.Index())
        {
            if ((mapFile, chain.Name) == OffFieldLine)
            {
                continue;
            }

            double chainFt = LengthFt([.. chain.NodeIds.Select(id => layout.Nodes[id].Position)]);
            double limitFt = LengthFt(drawnLines[index]) + (SnapAllowanceFtPerNode * chain.NodeIds.Count);
            if (chainFt > limitFt)
            {
                tooLong.Add($"{chain.Name} (feature {index}): chain {chainFt:F0} ft, limit {limitFt:F0} ft");
            }
        }

        Assert.True(tooLong.Count == 0, $"{mapFile}: {string.Join("; ", tooLong)}");
    }

    /// <summary>A map's spot, in the order the layout build numbers it.</summary>
    internal sealed record SpotPoint(string Name, double Lat, double Lon);

    /// <summary>Runs the layout build's spot nodes, vertex nodes and crossing detection, leaving the chains as edges are built from them.</summary>
    internal static (List<ProcessedTaxiway> Chains, AirportGroundLayout Layout) BuildChains(
        List<GeoJsonParser.TaxiwayFeature> features,
        List<SpotPoint> spots
    )
    {
        var layout = new AirportGroundLayout { AirportId = "TEST" };
        var coordIndex = new CoordinateIndex(GeoJsonParser.SnapToleranceDeg);
        int nextNodeId = 0;
        foreach (SpotPoint spot in spots)
        {
            int id = nextNodeId++;
            layout.Nodes[id] = new GroundNode
            {
                Id = id,
                Position = new LatLon(spot.Lat, spot.Lon),
                Type = GroundNodeType.Spot,
                Name = spot.Name,
            };
            coordIndex.Add(spot.Lat, spot.Lon, id);
        }

        var chains = new List<ProcessedTaxiway>();
        foreach (GeoJsonParser.TaxiwayFeature feature in features)
        {
            chains.Add(TaxiwayGraphBuilder.ProcessTaxiway(feature, layout, coordIndex, ref nextNodeId));
        }

        TaxiwayGraphBuilder.DetectIntersections(chains, layout, coordIndex, ref nextNodeId);
        return (chains, layout);
    }

    /// <summary>Reads a committed map's taxiway lines and spots in feature order.</summary>
    internal static (List<GeoJsonParser.TaxiwayFeature> Taxiways, List<SpotPoint> Spots) ReadMap(string mapFile)
    {
        string json = LeadingZeroRegex().Replace(File.ReadAllText(Path.Combine("TestData", mapFile)), "$1");
        using var doc = JsonDocument.Parse(json, LenientJson);
        var taxiways = new List<GeoJsonParser.TaxiwayFeature>();
        var spots = new List<SpotPoint>();
        foreach (JsonElement feature in doc.RootElement.GetProperty("features").EnumerateArray())
        {
            JsonElement props = feature.GetProperty("properties");
            JsonElement geometry = feature.GetProperty("geometry");
            string type = ReadText(props, "type");
            if (type == "taxiway")
            {
                taxiways.Add(new GeoJsonParser.TaxiwayFeature(ReadText(props, "name"), ReadLine(geometry)));
            }
            else if (type == "spot")
            {
                JsonElement point = geometry.GetProperty("coordinates");
                spots.Add(new SpotPoint(ReadText(props, "name"), point[1].GetDouble(), point[0].GetDouble()));
            }
        }

        return (taxiways, spots);
    }

    private static List<(double Lat, double Lon)> ReadLine(JsonElement geometry) =>
        [.. geometry.GetProperty("coordinates").EnumerateArray().Select(c => (c[1].GetDouble(), c[0].GetDouble()))];

    private static string ReadText(JsonElement props, string key)
    {
        JsonProperty property = props.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, key, StringComparison.OrdinalIgnoreCase));
        return property.Value.ValueKind == JsonValueKind.Undefined ? "" : property.Value.ToString();
    }

    private static bool RunsThrough(GroundEdge edge, GroundNode node)
    {
        LatLon from = edge.Nodes[0].Position;
        LatLon to = edge.Nodes[1].Position;
        if (edge.HasNode(node.Id) || (DistanceFt(node.Position, from) <= ClearOfEndsFt) || (DistanceFt(node.Position, to) <= ClearOfEndsFt))
        {
            return false;
        }

        (LatLon foot, double _, bool clamped) = GeoMath.FootOfPerpendicular(node.Position, from, to);
        return !clamped && (DistanceFt(node.Position, foot) <= OnEdgeFt);
    }

    private static double LengthFt(List<LatLon> points) => points.Zip(points.Skip(1), DistanceFt).Sum();

    private static double DistanceFt(LatLon a, LatLon b) => GeoMath.DistanceNm(a, b) * GeoMath.FeetPerNm;

    [GeneratedRegex(@"(?<=[:,\[]\s*)0+(\d)")]
    private static partial Regex LeadingZeroRegex();
}
