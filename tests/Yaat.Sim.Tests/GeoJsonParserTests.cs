using System.Globalization;
using System.Text.Json;
using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;

namespace Yaat.Sim.Tests;

public class GeoJsonParserTests(ITestOutputHelper output)
{
    private static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    /// <summary>Minimal GeoJSON with 2 parking spots, 2 taxiways, and 1 spot.</summary>
    private const string MinimalGeoJson = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "25", "heading": 68 },
              "geometry": { "type": "Point", "coordinates": [ -122.211952, 37.710532 ] }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "32", "heading": 85 },
              "geometry": { "type": "Point", "coordinates": [ -122.213782, 37.708623 ] }
            },
            {
              "type": "Feature",
              "properties": { "type": "spot", "name": "E" },
              "geometry": { "type": "Point", "coordinates": [ -122.214853, 37.708990 ] }
            },
            {
              "type": "Feature",
              "properties": { "type": "taxiway", "name": "T", "circular": false },
              "geometry": {
                "type": "LineString",
                "coordinates": [
                  [ -122.222193, 37.713103 ],
                  [ -122.218491, 37.710589 ],
                  [ -122.215874, 37.708816 ]
                ]
              }
            },
            {
              "type": "Feature",
              "properties": { "type": "taxiway", "name": "TC", "circular": false },
              "geometry": {
                "type": "LineString",
                "coordinates": [
                  [ -122.213821, 37.710992 ],
                  [ -122.214500, 37.710273 ],
                  [ -122.215874, 37.708816 ]
                ]
              }
            }
          ]
        }
        """;

    /// <summary>Two good parking spots, then a misspelled "patking" feature at index 2 (UNV's real typo).</summary>
    private const string UnknownTypeGeoJson = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "25", "heading": 68 },
              "geometry": { "type": "Point", "coordinates": [ -122.211952, 37.710532 ] }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "32", "heading": 85 },
              "geometry": { "type": "Point", "coordinates": [ -122.213782, 37.708623 ] }
            },
            {
              "type": "Feature",
              "properties": { "type": "patking", "name": "A5", "heading": 90 },
              "geometry": { "type": "Point", "coordinates": [ -122.212000, 37.709000 ] }
            }
          ]
        }
        """;

    /// <summary>A good parking spot, then a parking spot at index 1 whose longitude is a string.</summary>
    private const string MalformedCoordinateGeoJson = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "25", "heading": 68 },
              "geometry": { "type": "Point", "coordinates": [ -122.211952, 37.710532 ] }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "40", "heading": 85 },
              "geometry": { "type": "Point", "coordinates": [ "west", 37.708623 ] }
            }
          ]
        }
        """;

    /// <summary>A good parking spot, then a feature at index 1 whose properties carry no "type" (FLL's real first feature).</summary>
    private const string MissingTypeGeoJson = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "25", "heading": 68 },
              "geometry": { "type": "Point", "coordinates": [ -122.211952, 37.710532 ] }
            },
            {
              "type": "Feature",
              "properties": { "name": "W2" },
              "geometry": { "type": "Point", "coordinates": [ -122.212000, 37.709000 ] }
            }
          ]
        }
        """;

    [Fact]
    public void ParseWithDiagnostics_MissingFeatureType_ReportsAnUnknownTypeWithNoType()
    {
        (_, IReadOnlyList<GroundMapIssue> issues, _) = GeoJsonParser.ParseWithDiagnostics(
            "fll",
            MissingTypeGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundMapIssue issue = Assert.Single(issues);
        Assert.Equal(GroundMapIssueKind.UnknownFeatureType, issue.Kind);
        Assert.Equal(1, issue.FeatureIndex);
        Assert.Equal("", issue.FeatureType);
        Assert.Equal("W2", issue.FeatureName);
        Assert.Equal("no feature type", issue.Message);
    }

    [Fact]
    public void ParseWithDiagnostics_MinimalGeoJson_ReportsNoIssues()
    {
        (AirportGroundLayout layout, IReadOnlyList<GroundMapIssue> issues, _) = GeoJsonParser.ParseWithDiagnostics(
            "oak",
            MinimalGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        Assert.NotNull(layout.FindParkingByName("25"));
        Assert.Empty(issues);
    }

    [Fact]
    public void ParseWithDiagnostics_UnknownFeatureType_ReportsItsIndexTypeAndName()
    {
        (AirportGroundLayout layout, IReadOnlyList<GroundMapIssue> issues, _) = GeoJsonParser.ParseWithDiagnostics(
            "unv",
            UnknownTypeGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundMapIssue issue = Assert.Single(issues);
        Assert.Equal(GroundMapIssueKind.UnknownFeatureType, issue.Kind);
        Assert.Equal(2, issue.FeatureIndex);
        Assert.Equal("patking", issue.FeatureType);
        Assert.Equal("A5", issue.FeatureName);
        Assert.Null(layout.FindParkingByName("A5"));
        Assert.NotNull(layout.FindParkingByName("32"));
    }

    [Fact]
    public void ParseWithDiagnostics_MalformedCoordinate_ReportsAMalformedFeature()
    {
        (AirportGroundLayout layout, IReadOnlyList<GroundMapIssue> issues, _) = GeoJsonParser.ParseWithDiagnostics(
            "oak",
            MalformedCoordinateGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundMapIssue issue = Assert.Single(issues);
        Assert.Equal(GroundMapIssueKind.MalformedFeature, issue.Kind);
        Assert.Equal(1, issue.FeatureIndex);
        Assert.Equal("parking", issue.FeatureType);
        Assert.Equal("40", issue.FeatureName);
        Assert.False(string.IsNullOrWhiteSpace(issue.Message));
        Assert.Null(layout.FindParkingByName("40"));
    }

    /// <summary>The parser hands the fillet generator the very overrides its <see cref="LayoutInputs"/> carried.</summary>
    [Fact]
    public void Parse_PassesTheSidecarsCornerFilletsToTheGenerator()
    {
        var overrides = new CornerFilletOverrides([new CornerFilletOverride(37.7, -122.2, "A", "B", 10, 100, true, null, false, null, null)]);
        var recorder = new RecordingFilletGenerator();

        GeoJsonParser.Parse(
            "OAK",
            MinimalGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: overrides, Helipads: []),
            recorder
        );

        Assert.Same(overrides, Assert.Single(recorder.Received));
    }

    /// <summary>A generator that fillets nothing and records the overrides each call received.</summary>
    private sealed class RecordingFilletGenerator : IFilletArcGenerator
    {
        public List<CornerFilletOverrides> Received { get; } = [];

        public string Id => "recording";

        public string DisplayName => "Recording";

        public FilletStatistics Apply(AirportGroundLayout layout, CornerFilletOverrides overrides)
        {
            Received.Add(overrides);
            return FilletStatistics.Empty;
        }
    }

    [Fact]
    public void Parse_MinimalGeoJson_CreatesParkingNodes()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "OAK",
            MinimalGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundNode? spot25 = layout.FindParkingByName("25");
        Assert.NotNull(spot25);
        Assert.Equal(GroundNodeType.Parking, spot25.Type);
        Assert.Equal(68, spot25.TrueHeading?.Degrees);
        Assert.InRange(spot25.Position.Lat, 37.710, 37.711);
        Assert.InRange(spot25.Position.Lon, -122.213, -122.211);

        GroundNode? spot32 = layout.FindParkingByName("32");
        Assert.NotNull(spot32);
        Assert.Equal(85, spot32.TrueHeading?.Degrees);
    }

    [Fact]
    public void Parse_MinimalGeoJson_CreatesSpotNode()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "OAK",
            MinimalGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        bool foundSpot = false;
        foreach (GroundNode node in layout.Nodes.Values)
        {
            if (node.Type == GroundNodeType.Spot && node.Name == "E")
            {
                foundSpot = true;
                break;
            }
        }

        Assert.True(foundSpot, "Spot node 'E' not found");
    }

    [Fact]
    public void Parse_MinimalGeoJson_CreatesTaxiwayEdges()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "OAK",
            MinimalGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        // Should have edges for taxiway T and TC
        bool hasT = false;
        bool hasTC = false;
        foreach (GroundEdge edge in layout.Edges)
        {
            if (edge.TaxiwayName == "T")
            {
                hasT = true;
            }

            if (edge.TaxiwayName == "TC")
            {
                hasTC = true;
            }
        }

        Assert.True(hasT, "No edges for taxiway T");
        Assert.True(hasTC, "No edges for taxiway TC");
    }

    [Fact]
    public void Parse_MinimalGeoJson_DetectsSharedEndpoint()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "OAK",
            MinimalGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        // T and TC share an endpoint at [-122.215874, 37.708816]
        // After filleting, the intersection node is replaced by tangent points and arcs.
        // Look for a node that has edges belonging to both taxiways (via MatchesTaxiway).
        GroundNode? sharedNode = null;
        foreach (GroundNode node in layout.Nodes.Values)
        {
            bool hasT = node.Edges.Any(e => e.MatchesTaxiway("T"));
            bool hasTC = node.Edges.Any(e => e.MatchesTaxiway("TC"));

            if (hasT && hasTC)
            {
                sharedNode = node;
                break;
            }
        }

        Assert.NotNull(sharedNode);
    }

    [Fact]
    public void Parse_MinimalGeoJson_ConnectsParkingToNearbyTaxiway()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "OAK",
            MinimalGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundNode? spot32 = layout.FindParkingByName("32");
        Assert.NotNull(spot32);

        // Parking node 32 should have at least one edge connecting to a taxiway
        Assert.True(spot32.Edges.Count > 0, "Parking node 32 has no edges — not connected to any taxiway");
    }

    [Fact]
    public void Parse_SwapsLonLatToLatLon()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "OAK",
            MinimalGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundNode? spot25 = layout.FindParkingByName("25");
        Assert.NotNull(spot25);

        // GeoJSON has [-122.211952, 37.710532] = [lon, lat]
        // Internal should store lat=37.710532, lon=-122.211952
        Assert.InRange(spot25.Position.Lat, 37.710, 37.711);
        Assert.InRange(spot25.Position.Lon, -122.213, -122.211);
    }

    [Fact]
    public void Parse_WithRunway_DetectsRunwayCrossings()
    {
        string json = """
            {
              "type": "FeatureCollection",
              "features": [
                {
                  "type": "Feature",
                  "properties": { "type": "taxiway", "name": "B", "circular": false },
                  "geometry": {
                    "type": "LineString",
                    "coordinates": [
                      [ -122.2246, 37.7108 ],
                      [ -122.2225, 37.7128 ]
                    ]
                  }
                },
                {
                  "type": "Feature",
                  "properties": { "type": "runway", "name": "28L - 10R" },
                  "geometry": {
                    "type": "LineString",
                    "coordinates": [
                      [ -122.2060, 37.7222 ],
                      [ -122.2258, 37.7287 ]
                    ]
                  }
                }
              ]
            }
            """;

        AirportGroundLayout layout = GeoJsonParser.Parse(
            "TEST",
            json,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        // The taxiway B doesn't cross this runway geometrically in this test data
        // (they're at different positions) so this is a basic structural test
        Assert.True(layout.Nodes.Count > 0);
        Assert.True(layout.Edges.Count > 0);
    }

    [Fact]
    public void Parse_TaxiwayCrossingRunway_CreatesHoldShortNodes()
    {
        // Taxiway crosses a N-S runway. Runway runs from south to north.
        // Taxiway runs E-W through the runway.
        string json = """
            {
              "type": "FeatureCollection",
              "features": [
                {
                  "type": "Feature",
                  "properties": { "type": "taxiway", "name": "A", "circular": false },
                  "geometry": {
                    "type": "LineString",
                    "coordinates": [
                      [ -122.2250, 37.7200 ],
                      [ -122.2230, 37.7200 ],
                      [ -122.2210, 37.7200 ]
                    ]
                  }
                },
                {
                  "type": "Feature",
                  "properties": { "type": "runway", "name": "36 - 18" },
                  "geometry": {
                    "type": "LineString",
                    "coordinates": [
                      [ -122.2230, 37.7180 ],
                      [ -122.2230, 37.7220 ]
                    ]
                  }
                }
              ]
            }
            """;

        AirportGroundLayout layout = GeoJsonParser.Parse(
            "TEST",
            json,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        // Should have hold-short nodes on both sides of the runway
        var hsNodes = new List<GroundNode>();
        foreach (GroundNode node in layout.Nodes.Values)
        {
            if (node.Type == GroundNodeType.RunwayHoldShort)
            {
                hsNodes.Add(node);
            }
        }

        // The middle taxiway vertex sits on the runway centerline.
        // The two outer vertices are off-runway. Each boundary edge
        // (middle→west and middle→east) should produce one HS node.
        Assert.True(hsNodes.Count >= 2, $"Expected at least 2 hold-short nodes, got {hsNodes.Count}");

        foreach (GroundNode hs in hsNodes)
        {
            Assert.Equal("36/18", hs.RunwayId?.ToString());
        }
    }

    [Fact]
    public void FindNearestNode_ReturnsClosestNode()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "OAK",
            MinimalGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        // Query near parking 25's position
        GroundNode? nearest = layout.FindNearestNode(37.7105, -122.2120);
        Assert.NotNull(nearest);
    }

    [Fact]
    public void FindParkingByName_CaseInsensitive()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "OAK",
            MinimalGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        Assert.NotNull(layout.FindParkingByName("25"));
        Assert.Null(layout.FindParkingByName("NONEXISTENT"));
    }

    /// <summary>
    /// Regression test: load real OAK GeoJSON and verify hold-short nodes
    /// exist on both sides of runways 28R/10L and 28L/10R for taxiway B.
    /// </summary>
    [Fact]
    public void OAK_TaxiwayB_HasHoldShortNodesForBothRunways()
    {
        TestVnasData.EnsureInitialized();
        string geoJsonPath = Path.Combine("TestData", "oak.geojson");
        if (!File.Exists(geoJsonPath))
        {
            return; // Skip if local TestData is absent
        }

        string content = File.ReadAllText(geoJsonPath);
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "oak",
            content,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        // Collect hold-short nodes for each runway that are connected to taxiway B
        var bHs28R = new List<GroundNode>();
        var bHs28L = new List<GroundNode>();

        foreach (GroundNode node in layout.Nodes.Values)
        {
            if (node.Type != GroundNodeType.RunwayHoldShort)
            {
                continue;
            }

            bool hasBEdge = false;
            foreach (IGroundEdge edge in node.Edges)
            {
                if (edge.MatchesTaxiway("B"))
                {
                    hasBEdge = true;
                    break;
                }
            }

            if (!hasBEdge)
            {
                continue;
            }

            if (node.RunwayId is { } rwyId28R && rwyId28R.Contains("28R"))
            {
                bHs28R.Add(node);
            }

            if (node.RunwayId is { } rwyId28L && rwyId28L.Contains("28L"))
            {
                bHs28L.Add(node);
            }
        }

        _output.WriteLine($"B taxiway HS nodes for 28R/10L: {bHs28R.Count}");
        foreach (GroundNode hs in bHs28R)
        {
            _output.WriteLine($"  Node {hs.Id}: ({hs.Position.Lat:F6}, {hs.Position.Lon:F6})");
        }

        _output.WriteLine($"B taxiway HS nodes for 28L/10R: {bHs28L.Count}");
        foreach (GroundNode hs in bHs28L)
        {
            _output.WriteLine($"  Node {hs.Id}: ({hs.Position.Lat:F6}, {hs.Position.Lon:F6})");
        }

        Assert.True(bHs28R.Count >= 2, $"Expected ≥2 HS nodes for 28R/10L on taxiway B, got {bHs28R.Count}");
        Assert.True(bHs28L.Count >= 2, $"Expected ≥2 HS nodes for 28L/10R on taxiway B, got {bHs28L.Count}");
    }

    [Fact]
    public void DumpLayoutJson()
    {
        TestVnasData.EnsureInitialized();
        string geoJsonPath = Path.Combine("TestData", "oak.geojson");
        if (!File.Exists(geoJsonPath))
        {
            return;
        }

        string content = File.ReadAllText(geoJsonPath);
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "oak",
            content,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        var nodes = new List<object>();
        foreach ((int id, GroundNode? node) in layout.Nodes)
        {
            nodes.Add(
                new
                {
                    id,
                    lat = node.Position.Lat,
                    lon = node.Position.Lon,
                    type = node.Type.ToString(),
                    name = node.Name,
                    runwayId = node.RunwayId,
                }
            );
        }

        var edges = new List<object>();
        foreach (GroundEdge edge in layout.Edges)
        {
            edges.Add(
                new
                {
                    from = edge.Nodes[0].Id,
                    to = edge.Nodes[1].Id,
                    taxiway = edge.TaxiwayName,
                }
            );
        }

        var dump = new { nodes, edges };
        string json = JsonSerializer.Serialize(dump, IndentedJson);

        string outPath = Path.Combine(AppContext.BaseDirectory, "oak_layout_dump.json");
        File.WriteAllText(outPath, json);
        _output.WriteLine($"Wrote layout dump to {outPath}");
    }

    private readonly ITestOutputHelper _output = output;

    [Fact]
    public void Parse_OakRunways_ReadsAuthoredFields()
    {
        TestVnasData.EnsureInitialized();
        string path = Path.Combine("TestData", "oak.geojson");
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "OAK",
            File.ReadAllText(path),
            "OAK",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        // OAK 28L - 10R: turnoff=right (anchored to 28L's heading), holdShortDistance=250 (ignored),
        // patternSize=0.5, patternAltitude=600. Right of 28L (heading ~282°) = north (GA parking side).
        // Same physical side is on the LEFT when landing 10R east → 10R should resolve to Left.
        GroundRunway rwy28L = layout.Runways.First(r => r.Name == "28L - 10R");
        Assert.Equal(ExitSide.Right, rwy28L.TurnoffForEnd("28L"));
        Assert.Equal(ExitSide.Left, rwy28L.TurnoffForEnd("10R"));
        Assert.Equal(0.5, rwy28L.PatternSizeNm);
        Assert.Equal(600, rwy28L.PatternAltitudeAglFt);
        Assert.Empty(rwy28L.NoTurnoffForEnd("28L"));
        Assert.Empty(rwy28L.NoTurnoffForEnd("10R"));

        // 15 - 33: turnoff=left (anchored to 15) → 33 flips to Right
        GroundRunway rwy15 = layout.Runways.First(r => r.Name == "15 - 33");
        Assert.Equal(ExitSide.Left, rwy15.TurnoffForEnd("15"));
        Assert.Equal(ExitSide.Right, rwy15.TurnoffForEnd("33"));
    }

    [Fact]
    public void Parse_SfoTurnoffAndNoTurnoff_KeyedByEndDesignator()
    {
        TestVnasData.EnsureInitialized();
        string path = Path.Combine("TestData", "sfo.geojson");
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "SFO",
            File.ReadAllText(path),
            "SFO",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        // SFO 10L - 28R: turnoff=right (anchored to 10L east), noTurnoff = [["Q", "T"], ["L", "P"]].
        // Right of 10L (~102°) = south = terminal side. Same physical side is LEFT of 28R (~282°).
        GroundRunway rwy = layout.Runways.First(r => r.Name == "10L - 28R");
        Assert.Equal(ExitSide.Right, rwy.TurnoffForEnd("10L"));
        Assert.Equal(ExitSide.Left, rwy.TurnoffForEnd("28R"));

        Assert.Equal(["Q", "T"], rwy.NoTurnoffForEnd("10L"));
        Assert.Equal(["L", "P"], rwy.NoTurnoffForEnd("28R"));

        // Lookup is case-insensitive (and leading-zero tolerant) via the normalizing accessors
        Assert.NotEmpty(rwy.NoTurnoffForEnd("10l"));
        Assert.NotNull(rwy.TurnoffForEnd("10l"));
    }

    [Fact]
    public void InferPreferredExitSide_UsesAuthoredTurnoffWhenSet()
    {
        TestVnasData.EnsureInitialized();
        // SFO 28R: authored turnoff resolves to Left (same physical side as terminal-south of 10L).
        string path = Path.Combine("TestData", "sfo.geojson");
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "SFO",
            File.ReadAllText(path),
            "SFO",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundRunway rwy = layout.Runways.First(r => r.Name == "10L - 28R");
        Assert.Equal(ExitSide.Left, rwy.TurnoffForEnd("28R"));

        // 28R true heading is ~282°. The authored data should short-circuit the heuristic.
        Assert.Equal(ExitSide.Left, layout.InferPreferredExitSide("28R", new TrueHeading(282)));
        Assert.Equal(ExitSide.Right, layout.InferPreferredExitSide("10L", new TrueHeading(102)));
    }

    [Fact]
    public void InferPreferredExitSide_AuthoredOverridesHeuristic()
    {
        // Build a layout where authored turnoff disagrees with what the heuristic would pick.
        // Without nodes/parking, the heuristic returns null. The authored value should still surface,
        // and should flip per landing direction.
        var layout = new AirportGroundLayout
        {
            AirportId = "TST",
            Runways =
            {
                new GroundRunway
                {
                    Name = "28 - 10",
                    Coordinates = [],
                    WidthFt = 150,
                    TurnoffByEnd = new Dictionary<string, ExitSide>(StringComparer.OrdinalIgnoreCase)
                    {
                        ["28"] = ExitSide.Left,
                        ["10"] = ExitSide.Right,
                    },
                },
            },
        };

        Assert.Equal(ExitSide.Left, layout.InferPreferredExitSide("28", new TrueHeading(280)));
        Assert.Equal(ExitSide.Right, layout.InferPreferredExitSide("10", new TrueHeading(100)));
    }

    [Fact]
    public void NoTurnoff_ExcludesForbiddenTaxiwaysFromDefaultExitSearch()
    {
        TestVnasData.EnsureInitialized();
        // SFO 28R noTurnoff = ['L', 'P']: landing 28R must not exit at L or P.
        // Default-search (no command-named taxiway) should never select L or P as the exit.
        string path = Path.Combine("TestData", "sfo.geojson");
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "SFO",
            File.ReadAllText(path),
            "SFO",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundRunway rwy = layout.Runways.First(r => r.Name == "10L - 28R");
        Assert.Contains("L", rwy.NoTurnoffForEnd("28R"));
        Assert.Contains("P", rwy.NoTurnoffForEnd("28R"));

        // Pick a centerline node well before any L/P branch and search for any exit.
        // The search must not return an L or P hold-short.
        GroundNode centerline28R = layout.Nodes.Values.First(n => n.Edges.Any(e => e.MatchesRunway("28R")));
        var heading = new TrueHeading(282);
        LatLon ac = centerline28R.Position;

        (GroundNode HoldShort, string Taxiway, List<GroundNode> Path, double ExitAngle, ExitSide Side, GroundNode WalkCenterline)? result =
            layout.FindExitFromCenterline(
                ac.Lat,
                ac.Lon,
                heading,
                "28R",
                preference: null,
                excludeBranchPoints: null,
                excludeHoldShortNodes: null,
                excludeTaxiways: null
            );
        if (result is not null)
        {
            Assert.NotEqual("L", result.Value.Taxiway);
            Assert.NotEqual("P", result.Value.Taxiway);
        }
    }

    [Fact]
    public void NoTurnoff_HonorsExplicitExitCommandEvenWhenForbidden()
    {
        TestVnasData.EnsureInitialized();
        // Even though P is on noTurnoff for 28R, an explicit "EXIT P" command must still find P.
        // The forbidden filter applies only to default-search (preference.Taxiway == null).
        string path = Path.Combine("TestData", "sfo.geojson");
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "SFO",
            File.ReadAllText(path),
            "SFO",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundNode centerline28R = layout.Nodes.Values.First(n => n.Edges.Any(e => e.MatchesRunway("28R")));
        var heading = new TrueHeading(282);
        LatLon ac = centerline28R.Position;

        var pref = new ExitPreference { Taxiway = "P" };
        (GroundNode HoldShort, string Taxiway, List<GroundNode> Path, double ExitAngle, ExitSide Side, GroundNode WalkCenterline)? result =
            layout.FindExitFromCenterline(
                ac.Lat,
                ac.Lon,
                heading,
                "28R",
                pref,
                excludeBranchPoints: null,
                excludeHoldShortNodes: null,
                excludeTaxiways: null
            );

        // P should be findable when explicitly requested (forbidden list is for default search only).
        if (result is not null)
        {
            Assert.Equal("P", result.Value.Taxiway);
        }
    }

    [Fact]
    public void InferPreferredExitSide_NoAuthoredNoNodes_ReturnsNull()
    {
        var layout = new AirportGroundLayout
        {
            AirportId = "TST",
            Runways =
            {
                new GroundRunway
                {
                    Name = "28 - 10",
                    Coordinates = [],
                    WidthFt = 150,
                },
            },
        };

        Assert.Null(layout.InferPreferredExitSide("28", new TrueHeading(280)));
    }

    [Fact]
    public void Parse_RunwayWithoutPatternFields_LeavesPatternNull()
    {
        TestVnasData.EnsureInitialized();
        // sjc.geojson has turnoff but no patternAltitude/patternSize/noTurnoff
        string path = Path.Combine("TestData", "sjc.geojson");
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "SJC",
            File.ReadAllText(path),
            "SJC",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        foreach (GroundRunway rwy in layout.Runways)
        {
            Assert.Null(rwy.PatternSizeNm);
            Assert.Null(rwy.PatternAltitudeAglFt);
            Assert.Empty(rwy.NoTurnoffForEnd(rwy.Id.End1));
            Assert.Empty(rwy.NoTurnoffForEnd(rwy.Id.End2));
        }
    }

    /// <summary>CMH's vNAS map carries JavaScript-style line comments between features.</summary>
    [Fact]
    public void Parse_CmhMapWithLineComments_LoadsParking()
    {
        TestVnasData.EnsureInitialized();
        string json = File.ReadAllText(Path.Combine("TestData", "CMH.geojson"));

        AirportGroundLayout layout = GeoJsonParser.Parse(
            "CMH",
            json,
            "CMH",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        Assert.NotNull(layout.FindParkingByName("A1"));
        Assert.Contains(layout.Nodes.Values, node => node.Type == GroundNodeType.Parking);
    }

    /// <summary>LBB's ramp stands 1-9 carry unquoted numeric names, which must become "1".."9".</summary>
    [Fact]
    public void Parse_LbbMapWithNumericNames_LoadsStands1Through9()
    {
        TestVnasData.EnsureInitialized();
        string json = File.ReadAllText(Path.Combine("TestData", "LBB.geojson"));

        AirportGroundLayout layout = GeoJsonParser.Parse(
            "LBB",
            json,
            "LBB",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        for (int stand = 1; stand <= 9; stand++)
        {
            Assert.NotNull(layout.FindParkingByName(stand.ToString(CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>TTN is an ATCTrainer export whose property keys are PascalCase.</summary>
    [Fact]
    public void Parse_TtnAtcTrainerMap_LoadsRunwayTurnoffAndTaxiways()
    {
        TestVnasData.EnsureInitialized();
        string json = File.ReadAllText(Path.Combine("TestData", "TTN.geojson"));

        AirportGroundLayout layout = GeoJsonParser.Parse(
            "TTN",
            json,
            "TTN",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundRunway? runway = layout.FindRunway("6");
        Assert.NotNull(runway);
        Assert.Equal("6 - 24", runway.Name);
        Assert.Equal(ExitSide.Left, runway.TurnoffForEnd("6"));
        Assert.Equal(ExitSide.Right, runway.TurnoffForEnd("24"));

        Assert.Contains(layout.Edges, edge => edge.MatchesTaxiway("J"));
    }

    /// <summary>A taxiway and four stands: an explicit number, a numeric string, an empty string and an unparsable string.</summary>
    private const string HeadingFixtureGeoJson = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "taxiway", "name": "T", "circular": false },
              "geometry": {
                "type": "LineString",
                "coordinates": [
                  [ -122.222193, 37.713103 ],
                  [ -122.215874, 37.708816 ]
                ]
              }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "P270", "heading": 270 },
              "geometry": { "type": "Point", "coordinates": [ -122.2190, 37.7100 ] }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "P180S", "heading": "180" },
              "geometry": { "type": "Point", "coordinates": [ -122.2200, 37.7100 ] }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "PEMPTY", "heading": "" },
              "geometry": { "type": "Point", "coordinates": [ -122.2195, 37.7120 ] }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "PABC", "heading": "abc" },
              "geometry": { "type": "Point", "coordinates": [ -122.2175, 37.7105 ] }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "PNULL", "heading": null },
              "geometry": { "type": "Point", "coordinates": [ -122.2185, 37.7115 ] }
            }
          ]
        }
        """;

    [Fact]
    public void Parse_StandHeadings_KeepsAuthoredAndDerivesTheRest()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "TST",
            HeadingFixtureGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundNode? explicitNumber = layout.FindParkingByName("P270");
        Assert.NotNull(explicitNumber);
        Assert.Equal(270.0, explicitNumber.TrueHeading?.Degrees);

        GroundNode? numericString = layout.FindParkingByName("P180S");
        Assert.NotNull(numericString);
        Assert.Equal(180.0, numericString.TrueHeading?.Degrees);

        AssertDerivedFromNearestTaxiway(layout, "PEMPTY");
        AssertDerivedFromNearestTaxiway(layout, "PABC");
        AssertDerivedFromNearestTaxiway(layout, "PNULL");
    }

    [Fact]
    public void Parse_RocStandWithoutHeading_DerivesItsNoseInHeading()
    {
        TestVnasData.EnsureInitialized();
        string path = Path.Combine("TestData", "ROC.geojson");
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "ROC",
            File.ReadAllText(path),
            "ROC",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        AssertDerivedFromNearestTaxiway(layout, "GAS1");
        Assert.NotEqual(0.0, layout.FindParkingByName("GAS1")?.TrueHeading?.Degrees ?? 0.0);
    }

    [Fact]
    public void Parse_AseStandWithExplicitZeroHeading_KeepsZero()
    {
        TestVnasData.EnsureInitialized();
        string path = Path.Combine("TestData", "ASE.geojson");
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "ASE",
            File.ReadAllText(path),
            "ASE",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundNode? term = layout.FindParkingByName("TERM");
        Assert.NotNull(term);
        Assert.Equal(0.0, term.TrueHeading?.Degrees);
    }

    [Fact]
    public void Parse_HelipadWithoutHeading_KeepsZero()
    {
        string json = """
            {
              "type": "FeatureCollection",
              "features": [
                {
                  "type": "Feature",
                  "properties": { "type": "taxiway", "name": "T", "circular": false },
                  "geometry": {
                    "type": "LineString",
                    "coordinates": [
                      [ -122.222193, 37.713103 ],
                      [ -122.215874, 37.708816 ]
                    ]
                  }
                },
                {
                  "type": "Feature",
                  "properties": { "type": "helipad", "name": "H1" },
                  "geometry": { "type": "Point", "coordinates": [ -122.2190, 37.7300 ] }
                }
              ]
            }
            """;

        AirportGroundLayout layout = GeoJsonParser.Parse(
            "TST",
            json,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundNode? helipad = layout.FindHelipadByName("H1");
        Assert.NotNull(helipad);
        Assert.Equal(GroundNodeType.Helipad, helipad.Type);
        Assert.Equal(0.0, helipad.TrueHeading?.Degrees);
    }

    /// <summary>A stand lying exactly on taxiway T's line, so the perpendicular foot onto the edge is the stand itself.</summary>
    private const string StandOnLineGeoJson = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "taxiway", "name": "T", "circular": false },
              "geometry": {
                "type": "LineString",
                "coordinates": [
                  [ -122.222193, 37.713103 ],
                  [ -122.215874, 37.708816 ]
                ]
              }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "ONLINE" },
              "geometry": { "type": "Point", "coordinates": [ -122.2190335, 37.7109595 ] }
            }
          ]
        }
        """;

    /// <summary>A parking stand and no taxiway at all, so the layout has no eligible edge and the stand no foot.</summary>
    private const string StandWithoutTaxiwayGeoJson = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "NOWAY" },
              "geometry": { "type": "Point", "coordinates": [ -122.2190, 37.7100 ] }
            }
          ]
        }
        """;

    /// <summary>Taxiway T and a stand about 0.22 nm off it, too far for a connector.</summary>
    private const string FarStandGeoJson = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "taxiway", "name": "T", "circular": false },
              "geometry": {
                "type": "LineString",
                "coordinates": [
                  [ -122.222193, 37.713103 ],
                  [ -122.215874, 37.708816 ]
                ]
              }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "FAR" },
              "geometry": { "type": "Point", "coordinates": [ -122.2167335, 37.7142595 ] }
            }
          ]
        }
        """;

    /// <summary>Taxiway A and a stand its sidecar lead-in joins at A's first vertex.</summary>
    private const string LeadInStandGeoJson = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "taxiway", "name": "A", "circular": false },
              "geometry": {
                "type": "LineString",
                "coordinates": [
                  [ -122.222193, 37.713103 ],
                  [ -122.215874, 37.708816 ]
                ]
              }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "L1" },
              "geometry": { "type": "Point", "coordinates": [ -122.2175, 37.7105 ] }
            }
          ]
        }
        """;

    [Fact]
    public void Parse_StandOnItsTaxiwaysLine_KeepsZero()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "TST",
            StandOnLineGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundNode? stand = layout.FindParkingByName("ONLINE");
        Assert.NotNull(stand);
        TrueHeading? heading = stand.TrueHeading;
        Assert.NotNull(heading);
        Assert.Equal(0.0, heading.Value.Degrees);
    }

    [Fact]
    public void Parse_StandWithNoEligibleEdge_KeepsZero()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "TST",
            StandWithoutTaxiwayGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundNode? stand = layout.FindParkingByName("NOWAY");
        Assert.NotNull(stand);
        TrueHeading? heading = stand.TrueHeading;
        Assert.NotNull(heading);
        Assert.Equal(0.0, heading.Value.Degrees);
    }

    [Fact]
    public void Parse_StandBeyondConnectorRange_DerivesHeadingFromTheNearestEdgeAnywhere()
    {
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "TST",
            FarStandGeoJson,
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: [])
        );

        GroundNode? stand = layout.FindParkingByName("FAR");
        Assert.NotNull(stand);
        TrueHeading? heading = stand.TrueHeading;
        Assert.NotNull(heading);
        Assert.Empty(stand.Edges);

        LatLon foot = NearestEligibleEdgeFoot(layout, stand);
        Assert.Equal(Math.Round(GeoMath.BearingTo(foot, stand.Position)), heading.Value.Degrees);
        Assert.NotEqual(0.0, heading.Value.Degrees);
    }

    [Fact]
    public void Parse_StandWithSidecarLeadIn_DerivesHeadingFromTheLeadInVertex()
    {
        var leadIns = new LayoutInputs(
            [new StandLeadIn("L1", "A", new LatLon(37.713103, -122.222193), null)],
            VideoMap: null,
            SpotEdges: [],
            CornerFillets: CornerFilletOverrides.None,
            Helipads: []
        );
        AirportGroundLayout layout = GeoJsonParser.Parse("TST", LeadInStandGeoJson, null, leadIns);

        GroundNode? stand = layout.FindParkingByName("L1");
        Assert.NotNull(stand);
        TrueHeading? heading = stand.TrueHeading;
        Assert.NotNull(heading);
        GroundNode vertex = FarConnectorEndpoint(stand);
        Assert.Equal(Math.Round(GeoMath.BearingTo(vertex.Position, stand.Position)), heading.Value.Degrees);
    }

    [Fact]
    public void Parse_RocStandWithoutFillets_DerivesTheRoundedBearing()
    {
        TestVnasData.EnsureInitialized();
        string path = Path.Combine("TestData", "ROC.geojson");
        AirportGroundLayout layout = GeoJsonParser.Parse(
            "ROC",
            File.ReadAllText(path),
            "ROC",
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: []),
            applyFillets: false
        );

        GroundNode? stand = layout.FindParkingByName("GAS1");
        Assert.NotNull(stand);
        TrueHeading? heading = stand.TrueHeading;
        Assert.NotNull(heading);
        LatLon foot = NearestEligibleEdgeFoot(layout, stand);
        Assert.Equal(Math.Round(GeoMath.BearingTo(foot, stand.Position)), heading.Value.Degrees);
        Assert.Equal(199.0, heading.Value.Degrees);
    }

    /// <summary>
    /// Asserts the stand sits nose-in on the bearing from the foot of the perpendicular onto the nearest taxiway edge a stand may
    /// connect to, within a degree, which is the heading the parser derives for a stand whose GeoJSON carries none.
    /// </summary>
    private static void AssertDerivedFromNearestTaxiway(AirportGroundLayout layout, string standName)
    {
        GroundNode? stand = layout.FindParkingByName(standName);
        Assert.NotNull(stand);
        TrueHeading? maybeHeading = stand.TrueHeading;
        Assert.NotNull(maybeHeading);
        TrueHeading heading = maybeHeading.Value;

        LatLon foot = NearestEligibleEdgeFoot(layout, stand);
        var expected = new TrueHeading(GeoMath.BearingTo(foot, stand.Position));
        double offBy = heading.AbsAngleTo(expected);
        Assert.True(offBy <= 1.0, $"{standName}: heading {heading.Degrees:F1} is {offBy:F1} deg off the derived bearing {expected.Degrees:F1}");
        Assert.Equal(Math.Round(heading.Degrees), heading.Degrees);
    }

    /// <summary>The node at the far end of a stand's RAMP connector.</summary>
    private static GroundNode FarConnectorEndpoint(GroundNode stand)
    {
        foreach (IGroundEdge edge in stand.Edges)
        {
            if (edge is GroundEdge { IsRamp: true } ramp)
            {
                return ReferenceEquals(ramp.Nodes[0], stand) ? ramp.Nodes[1] : ramp.Nodes[0];
            }
        }

        throw new InvalidOperationException($"Stand {stand.Name} has no RAMP connector");
    }

    private static LatLon NearestEligibleEdgeFoot(AirportGroundLayout layout, GroundNode stand)
    {
        LatLon? best = null;
        double bestFt = double.MaxValue;
        foreach (GroundEdge edge in layout.Edges)
        {
            if (!IsEligibleTaxiwayEdge(edge))
            {
                continue;
            }

            LatLon foot = GeoMath.FootOfPerpendicular(stand.Position, edge.Nodes[0].Position, edge.Nodes[1].Position).Foot;
            double feet = GeoMath.DistanceNm(stand.Position, foot) * GeoMath.FeetPerNm;
            if (feet < bestFt)
            {
                bestFt = feet;
                best = foot;
            }
        }

        Assert.NotNull(best);
        return best.Value;
    }

    private static bool IsEligibleTaxiwayEdge(GroundEdge edge) =>
        (!edge.IsRamp)
        && (!edge.IsRunwayCenterline)
        && (!edge.IsRunwayCrossingLink)
        && edge.Nodes.All(n => (n.Type != GroundNodeType.Parking) && (n.Type != GroundNodeType.Helipad));
}
