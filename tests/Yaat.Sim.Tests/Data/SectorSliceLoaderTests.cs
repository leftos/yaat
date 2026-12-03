using Xunit;
using Yaat.Sim.Data;
using Yaat.Sim.Data.SectorSlices;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Data;

public sealed class SectorSliceLoaderTests
{
    private static readonly string ShippedArtccs = Path.Combine(AppContext.BaseDirectory, "Data", "ARTCCs");

    private static readonly (string RelativePath, string Content)[] GoodFiles =
    [
        ("center/good.geojson", ShapeFile(0, 100)),
        ("tracon/a/f.geojson", ShapeFile(0, 100)),
        ("tracon/a/bad.geojson", "{"),
    ];

    private const string GoodArea = """
        { "name": "Good", "kind": "center",
          "sectors": [ { "name": "G", "owner": { "facility": "ZZZ", "positionId": "PG" }, "shape": "center/good.geojson" } ] }
        """;

    [Fact]
    public void LoadAll_ShippedZoa_LoadsEveryAreaWithNoWarnings()
    {
        SectorSliceCatalog catalog = SectorSliceLoader.LoadAll(ShippedArtccs);

        Assert.Empty(catalog.Warnings);
        SectorArea[] center = [.. catalog.Areas.Where(a => a.Kind == SectorAreaKind.Center)];
        SectorArea[] tracon = [.. catalog.Areas.Where(a => a.Kind == SectorAreaKind.Tracon)];
        Assert.Equal(5, center.Length);
        Assert.Equal(8, tracon.Length);
        Assert.Equal(22, center.Sum(a => a.Sectors.Count));
        Assert.Equal(25, tracon.Sum(a => a.Sectors.Count));
    }

    [Fact]
    public void EveryOwner_ResolvesInTheZoaSnapshot()
    {
        ArtccConfigRoot? zoa = TestArtccConfig.LoadZoa();
        Assert.NotNull(zoa);
        Dictionary<string, FacilityConfig> facilities = new(StringComparer.Ordinal);
        CollectFacilities(zoa.Facility, facilities);
        SectorSliceCatalog catalog = SectorSliceLoader.LoadAll(ShippedArtccs);

        foreach (SectorArea area in catalog.Areas)
        {
            foreach (SectorDefinition sector in area.Sectors)
            {
                string where = $"{area.Name} {sector.Name}";
                Assert.True(
                    facilities.TryGetValue(sector.Owner.Facility, out FacilityConfig? facility),
                    $"{where}: no facility {sector.Owner.Facility}"
                );
                Assert.True(facility.Positions.Any(p => p.Id == sector.Owner.PositionId), $"{where}: no position {sector.Owner.PositionId}");
            }
        }
    }

    [Fact]
    public void EveryArea_HasAShapeForEveryFlowItsRulesName()
    {
        SectorSliceCatalog catalog = SectorSliceLoader.LoadAll(ShippedArtccs);

        foreach (SectorArea area in catalog.Areas.Where(a => a.Kind == SectorAreaKind.Tracon))
        {
            string[] flows = [.. area.FlowRules.Select(r => r.Flow).Append(area.DefaultFlow!).Distinct(StringComparer.Ordinal)];
            foreach (SectorDefinition sector in area.Sectors)
            {
                foreach (string flow in flows)
                {
                    Assert.True(sector.ShelvesFor(flow).Count > 0, $"{area.Name} {sector.Name}: no shape for {flow}");
                }
            }
        }
    }

    [Fact]
    public void LoadAll_MalformedEntries_WarnsPerEntryAndLoadsTheRest()
    {
        string root = Path.Combine(Path.GetTempPath(), "yaat-sector-slice-tests", Guid.NewGuid().ToString("N"));
        string category = Path.Combine(root, "ZZZ", "SectorSlices");
        Directory.CreateDirectory(Path.Combine(category, "center"));
        File.WriteAllText(Path.Combine(category, "index.json"), MalformedIndex);
        File.WriteAllText(Path.Combine(category, "center", "one.geojson"), MalformedShape);

        try
        {
            SectorSliceCatalog catalog = SectorSliceLoader.LoadAll(root);

            Assert.Equal(3, catalog.Warnings.Count);
            Assert.Contains(
                catalog.Warnings,
                w => w.Contains("one.geojson#1", StringComparison.Ordinal) && w.Contains("positions", StringComparison.Ordinal)
            );
            Assert.Contains(
                catalog.Warnings,
                w => w.Contains("one.geojson#2", StringComparison.Ordinal) && w.Contains("maxAlt", StringComparison.Ordinal)
            );
            Assert.Contains(catalog.Warnings, w => w.Contains("missing.geojson", StringComparison.Ordinal));
            SectorArea area = Assert.Single(catalog.Areas);
            SectorDefinition sector = Assert.Single(area.Sectors);
            Assert.Equal("1", sector.Name);
            SectorShelf shelf = Assert.Single(sector.ShelvesFor(null));
            Assert.Equal(0, shelf.MinAlt);
            Assert.Equal(100, shelf.MaxAlt);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("string coordinate", "a coordinate is not a number", 1)]
    [InlineData("overflowing coordinate", "a coordinate is not a number", 1)]
    [InlineData("non-object feature", "feature is not an object", 1)]
    [InlineData("numeric geometry type", "geometry type is not a string", 1)]
    [InlineData("two-ring polygon", "ignoring the holes", 2)]
    [InlineData("non-Polygon geometry", "geometry is not a Polygon", 1)]
    [InlineData("empty ring", null, 0)]
    public void LoadAll_MalformedFeature_WarnsAsExpectedAndLoadsTheRestOfTheFile(string caseName, string? warningText, int expectedShelves)
    {
        SectorSliceCatalog catalog = LoadFromTemp(CenterIndex("center/one.geojson"), ("center/one.geojson", MalformedFeatureShape(caseName)));

        if (warningText is null)
        {
            Assert.Empty(catalog.Warnings);
        }
        else
        {
            string warning = Assert.Single(catalog.Warnings);
            Assert.Contains(warningText, warning, StringComparison.Ordinal);
            Assert.Contains("one.geojson#0", warning, StringComparison.Ordinal);
        }

        SectorDefinition sector = Assert.Single(Assert.Single(catalog.Areas).Sectors);
        Assert.Equal(expectedShelves, sector.ShelvesFor(null).Count);
    }

    [Theory]
    [InlineData("null area", "areas[0]: is null")]
    [InlineData("null sector", "sectors[0]: is null")]
    [InlineData("null flow rule", "flowRules[0]: is null")]
    [InlineData("null runway", "a runway ident is blank")]
    [InlineData("blank runway", "a runway ident is blank")]
    public void LoadAll_NullArrayElement_WarnsAndLoadsTheRest(string caseName, string warningText)
    {
        SectorSliceCatalog catalog = LoadFromTemp(MalformedElementIndex(caseName), GoodFiles);

        Assert.Contains(catalog.Warnings, w => w.Contains(warningText, StringComparison.Ordinal));
        Assert.Contains(catalog.Areas, a => a.Name == "Good");
    }

    [Theory]
    [InlineData("null shape value", "shapes.SFOW: no shape file")]
    [InlineData("shapes key outside flows", "is not one of the area's flows")]
    [InlineData("flow with no shape", "no shape for flow 'SFOE'")]
    [InlineData("malformed flow rule", "needs flow, airport, runways and on")]
    [InlineData("unknown kind", "is neither center nor tracon")]
    [InlineData("tracon without a defaultFlow", "a tracon area needs a defaultFlow")]
    [InlineData("shared malformed shape", "Failed to parse")]
    public void LoadAll_MalformedIndexEntry_WarnsOnceAndLoadsTheRest(string caseName, string warningText)
    {
        SectorSliceCatalog catalog = LoadFromTemp(MalformedAreaIndex(caseName), GoodFiles);

        string warning = Assert.Single(catalog.Warnings);
        Assert.Contains(warningText, warning, StringComparison.Ordinal);
        Assert.Contains(catalog.Areas, a => a.Name == "Good");
    }

    [Fact]
    public void LoadAll_RuleRunwayInShortForm_MatchesTheZeroPaddedActiveRunway()
    {
        SectorSliceCatalog catalog = LoadFromTemp(
            """
            {
              "areas": [
                { "name": "Test", "kind": "tracon", "defaultFlow": "SFOW",
                  "flowRules": [ { "flow": "SFOE", "airport": "KSFO", "on": "any", "runways": ["1L"] } ],
                  "sectors": [
                    { "name": "S", "owner": { "facility": "ZZZ", "positionId": "P1" },
                      "shapes": { "SFOW": "tracon/a/f.geojson", "SFOE": "tracon/a/f.geojson" } }
                  ] }
              ]
            }
            """,
            ("tracon/a/f.geojson", ShapeFile(0, 100))
        );

        SectorArea area = Assert.Single(catalog.Areas);
        ActiveRunways padded = ActiveRunways.Empty.With("SFO", [new ActiveRunway("01L", ActiveRunwayUse.Both)]);
        Assert.Equal("SFOE", area.FlowFor(padded));
    }

    [Fact]
    public void NavigationDatabase_DefaultInstanceCarriesZoaAndForTestingIsEmpty()
    {
        Assert.NotEmpty(NavigationDatabase.Instance.SectorSlices.Areas);
        Assert.Same(SectorSliceCatalog.Empty, NavigationDatabase.ForTesting().SectorSlices);
    }

    private static SectorSliceCatalog LoadFromTemp(string indexJson, params (string RelativePath, string Content)[] files)
    {
        string root = Path.Combine(Path.GetTempPath(), "yaat-sector-slice-tests", Guid.NewGuid().ToString("N"));
        string category = Path.Combine(root, "ZZZ", "SectorSlices");
        Directory.CreateDirectory(category);
        try
        {
            File.WriteAllText(Path.Combine(category, "index.json"), indexJson);
            foreach ((string relativePath, string content) in files)
            {
                string filePath = Path.Combine(category, relativePath);
                string? parent = Path.GetDirectoryName(filePath);
                if (parent is not null)
                {
                    Directory.CreateDirectory(parent);
                }

                File.WriteAllText(filePath, content);
            }

            return SectorSliceLoader.LoadAll(root);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static string CenterIndex(string shapePath) =>
        $$"""
            {
              "areas": [
                { "name": "Test", "kind": "center",
                  "sectors": [ { "name": "1", "owner": { "facility": "ZZZ", "positionId": "P1" }, "shape": "{{shapePath}}" } ] }
              ]
            }
            """;

    private static string MalformedAreaIndex(string caseName)
    {
        string area = caseName switch
        {
            "null shape value" => TraconArea(
                """
                "shapes": { "SFOW": null }
                """
            ),
            "shapes key outside flows" => TraconArea(
                """
                "shapes": { "SFOW": "tracon/a/f.geojson", "BOGUS": "tracon/a/f.geojson" }
                """
            ),
            "flow with no shape" => TraconArea(
                """
                "shapes": { "SFOW": "tracon/a/f.geojson" }
                """,
                """{ "flow": "SFOE", "airport": "KSFO", "on": "any", "runways": ["19L"] }"""
            ),
            "malformed flow rule" => TraconArea(
                """
                "shapes": { "SFOW": "tracon/a/f.geojson" }
                """,
                """{ "flow": "SFOE", "airport": "KSFO" }"""
            ),
            "shared malformed shape" => TraconArea(
                """
                "shapes": { "SFOW": "tracon/a/bad.geojson", "SFOE": "tracon/a/bad.geojson" }
                """,
                """{ "flow": "SFOE", "airport": "KSFO", "on": "any", "runways": ["19L"] }"""
            ),
            "tracon without a defaultFlow" => """
                { "name": "Test", "kind": "tracon", "flowRules": [], "sectors": [] }
                """,
            _ => """
                { "name": "Test", "kind": "ocean", "sectors": [] }
                """,
        };

        return $$"""
            { "areas": [ {{area}}, {{GoodArea}} ] }
            """;
    }

    private static string MalformedElementIndex(string caseName)
    {
        string areas = caseName switch
        {
            "null area" => $$"""[ null, {{GoodArea}} ]""",
            "null sector" => $$"""
                [
                  { "name": "Test", "kind": "center",
                    "sectors": [
                      null,
                      { "name": "1", "owner": { "facility": "ZZZ", "positionId": "P1" }, "shape": "center/good.geojson" } ] },
                  {{GoodArea}}
                ]
                """,
            "null flow rule" => $$"""
                [
                  { "name": "Test", "kind": "tracon", "defaultFlow": "SFOW", "flowRules": [ null ], "sectors": [] },
                  {{GoodArea}}
                ]
                """,
            _ => $$"""
                [
                  { "name": "Test", "kind": "tracon", "defaultFlow": "SFOW",
                    "flowRules": [ { "flow": "SFOE", "airport": "KSFO", "on": "any", "runways": [{{RunwayCase(caseName)}}, "19L"] } ],
                    "sectors": [
                      { "name": "S", "owner": { "facility": "ZZZ", "positionId": "P1" },
                        "shapes": { "SFOW": "tracon/a/f.geojson", "SFOE": "tracon/a/f.geojson" } } ] },
                  {{GoodArea}}
                ]
                """,
        };

        return $$"""{ "areas": {{areas}} }""";
    }

    private static string RunwayCase(string caseName) => caseName == "blank runway" ? "\"\"" : "null";

    private static string TraconArea(string sectorFields, string rules = "") =>
        $$"""
            { "name": "Test", "kind": "tracon", "defaultFlow": "SFOW",
              "flowRules": [ {{rules}} ],
              "sectors": [ { "name": "S", "owner": { "facility": "ZZZ", "positionId": "P1" }, {{sectorFields}} } ] }
            """;

    private static string MalformedFeatureShape(string caseName) =>
        caseName switch
        {
            "string coordinate" => """
                { "type": "FeatureCollection", "features": [
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 50 },
                    "geometry": { "type": "Polygon", "coordinates": [[["-122", 37], [-121, 37], [-121, 38], [-122, 38], ["-122", 37]]] } },
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 100 },
                    "geometry": { "type": "Polygon", "coordinates": [[[-122, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]]] } }
                ] }
                """,
            "non-object feature" => """
                { "type": "FeatureCollection", "features": [
                  42,
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 100 },
                    "geometry": { "type": "Polygon", "coordinates": [[[-122, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]]] } }
                ] }
                """,
            "numeric geometry type" => """
                { "type": "FeatureCollection", "features": [
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 50 },
                    "geometry": { "type": 7, "coordinates": [[[-122, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]]] } },
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 100 },
                    "geometry": { "type": "Polygon", "coordinates": [[[-122, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]]] } }
                ] }
                """,
            "two-ring polygon" => """
                { "type": "FeatureCollection", "features": [
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 50 },
                    "geometry": { "type": "Polygon", "coordinates": [
                      [[-122, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]],
                      [[-121.9, 37.1], [-121.8, 37.1], [-121.8, 37.2], [-121.9, 37.2], [-121.9, 37.1]] ] } },
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 100 },
                    "geometry": { "type": "Polygon", "coordinates": [[[-122, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]]] } }
                ] }
                """,
            "overflowing coordinate" => """
                { "type": "FeatureCollection", "features": [
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 50 },
                    "geometry": { "type": "Polygon", "coordinates": [[[1e400, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]]] } },
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 100 },
                    "geometry": { "type": "Polygon", "coordinates": [[[-122, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]]] } }
                ] }
                """,
            "empty ring" => """
                { "type": "FeatureCollection", "features": [
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 50 },
                    "geometry": { "type": "Polygon", "coordinates": [[]] } }
                ] }
                """,
            _ => """
                { "type": "FeatureCollection", "features": [
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 50 },
                    "geometry": { "type": "LineString", "coordinates": [[-122, 37], [-121, 37]] } },
                  { "type": "Feature", "properties": { "minAlt": 0, "maxAlt": 100 },
                    "geometry": { "type": "Polygon", "coordinates": [[[-122, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]]] } }
                ] }
                """,
        };

    private static string ShapeFile(int minAlt, int maxAlt) =>
        $$"""
            { "type": "FeatureCollection", "features": [
              { "type": "Feature", "properties": { "minAlt": {{minAlt}}, "maxAlt": {{maxAlt}} },
                "geometry": { "type": "Polygon", "coordinates": [[[-122, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]]] } }
            ] }
            """;

    private static void CollectFacilities(FacilityConfig facility, Dictionary<string, FacilityConfig> facilities)
    {
        facilities.TryAdd(facility.Id, facility);
        foreach (FacilityConfig child in facility.ChildFacilities)
        {
            CollectFacilities(child, facilities);
        }
    }

    private const string MalformedIndex = """
        {
          "source": "test",
          "areas": [
            {
              "name": "Test",
              "kind": "center",
              "sectors": [
                { "name": "1", "owner": { "facility": "ZZZ", "positionId": "P1" }, "shape": "center/one.geojson" },
                { "name": "2", "owner": { "facility": "ZZZ", "positionId": "P2" }, "shape": "center/missing.geojson" }
              ]
            }
          ]
        }
        """;

    private const string MalformedShape = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "minAlt": 0, "maxAlt": 100 },
              "geometry": { "type": "Polygon", "coordinates": [[[-122, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]]] }
            },
            {
              "type": "Feature",
              "properties": { "minAlt": 0, "maxAlt": 50 },
              "geometry": { "type": "Polygon", "coordinates": [[[-122, 37], [-121, 37], [-122, 37]]] }
            },
            {
              "type": "Feature",
              "properties": { "minAlt": 0 },
              "geometry": { "type": "Polygon", "coordinates": [[[-122, 37], [-121, 37], [-121, 38], [-122, 38], [-122, 37]]] }
            }
          ]
        }
        """;
}
