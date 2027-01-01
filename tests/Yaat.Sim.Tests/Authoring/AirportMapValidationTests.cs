using System.Text.Json.Nodes;
using Xunit;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="AirportMapValidation"/> on the committed OAK map: the clean map reports nothing, a stand dragged just past the
/// parser's connection range reports the validator's orphan-node warning with that feature's index, the issue carries the
/// layout node it names and the result lists the stands no taxiway reaches (a stand joined only into a smaller island as well
/// as an orphan), and a document the parser cannot read is reported as an issue naming the feature instead of thrown.
/// </summary>
public class AirportMapValidationTests
{
    private static readonly string OakPath = Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson");

    // OAK's first parking feature, stand "25", pinned by index in the committed map.
    private const int Stand25Index = 0;

    public AirportMapValidationTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void CleanOak_ReportsNoIssues()
    {
        AirportMapValidationResult result = AirportMapValidation.Run(Oak(), "OAK", "OAK", TestLayoutInputs.For("OAK", null));

        Assert.Empty(result.Issues);
        Assert.NotNull(result.Layout);
    }

    // ELP's committed map has both: a fillet arc out of line at the runway, and a piece of the taxiways cut off.
    [Fact]
    public void AnIssue_CarriesTheValidatorsValues()
    {
        var map = AirportMapDocument.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "ELP.geojson")));

        AirportMapValidationResult result = AirportMapValidation.Run(map, "ELP", "ELP", TestLayoutInputs.For("ELP", null));

        AirportMapIssue arc = result.Issues.First(i => (i.Code == "arc-tangent-misaligned") && (i.TaxiwayName == "G - RWY04/22"));
        Assert.Equal(45, arc.AngleDeg);
        Assert.Null(arc.RadiusFt);
        Assert.Null(arc.TaxiwayNames);
        Assert.Null(arc.NodeCount);
        AirportMapIssue island = Assert.Single(result.Issues, i => i.Code == "disconnected-subgraph");
        Assert.Null(island.TaxiwayName);
        Assert.Equal(30, island.NodeCount);
        Assert.Equal(10, island.TaxiwayNames!.Count);
        Assert.Contains("Y1 - RWY08L/26R", island.TaxiwayNames);
    }

    [Fact]
    public void ParkingMovedOffEveryTaxiway_ReportsOrphanNodeWithItsFeatureIndex()
    {
        AirportMapDocument document = Oak();
        MapPosition stand = document.Features[Stand25Index].Coordinates[0];
        MapPosition away = new(stand.Lon, stand.Lat + (0.2 / 60.0));
        AirportMapDocument edited = MapEdits.MoveVertex(document, Stand25Index, 0, away);

        AirportMapValidationResult result = AirportMapValidation.Run(edited, "OAK", "OAK", TestLayoutInputs.For("OAK", null));

        AirportMapIssue orphan = Assert.Single(result.Issues, issue => issue.Code == "orphan-node");
        Assert.Equal(Stand25Index, orphan.FeatureIndex);
        Assert.Contains("GeoJson:parking", orphan.Message, StringComparison.Ordinal);
        Assert.NotNull(result.Layout);
    }

    [Fact]
    public void AnOrphanedStand_CarriesItsLayoutNodesPositionAndId()
    {
        AirportMapDocument document = Oak();
        MapPosition away = MovedOffTheGraph(document);
        AirportMapDocument edited = MapEdits.MoveVertex(document, Stand25Index, 0, away);

        AirportMapValidationResult result = AirportMapValidation.Run(edited, "OAK", "OAK", TestLayoutInputs.For("OAK", null));

        AirportMapIssue orphan = Assert.Single(result.Issues, issue => issue.Code == "orphan-node");
        GroundNode node = Assert.Single(orphan.NodeIds.Select(id => result.Layout!.Nodes[id]));
        Assert.Equal(GroundNodeType.Parking, node.Type);
        Assert.Equal(away.Lat, node.Position.Lat);
        Assert.Equal(away.Lon, node.Position.Lon);
        Assert.Equal(node.Position.Lat, orphan.Position!.Value.Lat);
        Assert.Equal(node.Position.Lon, orphan.Position.Value.Lon);
    }

    [Fact]
    public void AStandMovedOffTheGraph_IsDisconnected_WhileThatStandOnTheCleanMapIsNot()
    {
        AirportMapDocument clean = Oak();
        MapPosition at = clean.Features[Stand25Index].Coordinates[0];
        AirportMapValidationResult connected = AirportMapValidation.Run(clean, "OAK", "OAK", TestLayoutInputs.For("OAK", null));

        Assert.DoesNotContain(connected.DisconnectedStands, node => IsAt(node, at));

        MapPosition away = MovedOffTheGraph(clean);
        AirportMapDocument edited = MapEdits.MoveVertex(clean, Stand25Index, 0, away);
        AirportMapValidationResult result = AirportMapValidation.Run(edited, "OAK", "OAK", TestLayoutInputs.For("OAK", null));

        GroundNode stand = Assert.Single(result.DisconnectedStands, node => IsAt(node, away));
        Assert.Equal(GroundNodeType.Parking, stand.Type);
    }

    [Fact]
    public void AStandWhoseEdgesLeadOnlyIntoASmallerIsland_IsListedAsDisconnected()
    {
        AirportMapValidationResult result = AirportMapValidation.Run(
            AirportMapDocument.Read(TwoIslandsMap),
            "OAK",
            "OAK",
            TestLayoutInputs.For("OAK", null)
        );

        Assert.NotNull(result.Layout);
        GroundNode island = Assert.Single(result.DisconnectedStands, node => string.Equals(node.Name, "P2", StringComparison.Ordinal));
        Assert.Equal(GroundNodeType.Parking, island.Type);
        Assert.NotEmpty(island.Edges);
        Assert.DoesNotContain(result.DisconnectedStands, node => string.Equals(node.Name, "P1", StringComparison.Ordinal));
    }

    [Fact]
    public void NonObjectGeometryFeature_IsReportedAsAnIssueInsteadOfThrown()
    {
        var document = AirportMapDocument.Read(StringGeometryMap);
        Assert.Null(document.Features[0].GeometryType);

        AirportMapValidationResult result = AirportMapValidation.Run(document, "OAK", "OAK", TestLayoutInputs.For("OAK", null));

        AirportMapIssue issue = Assert.Single(result.Issues);
        Assert.Equal("malformed-feature", issue.Code);
        Assert.Equal(0, issue.FeatureIndex);
        Assert.Contains("(feature 1)", issue.Message, StringComparison.Ordinal);
        Assert.NotNull(result.Layout);
    }

    [Fact]
    public void FeatureWithoutGeometry_IsReportedAsAParseFailureNamingItsFeature()
    {
        var document = AirportMapDocument.Read(FeatureWithoutGeometryMap);
        Assert.Null(document.Features[0].GeometryType);

        AirportMapValidationResult result = AirportMapValidation.Run(document, "OAK", "OAK", TestLayoutInputs.For("OAK", null));

        AirportMapIssue issue = Assert.Single(result.Issues);
        Assert.Equal("parse-failure", issue.Code);
        Assert.Equal(0, issue.FeatureIndex);
        Assert.Contains("geometry", issue.Message, StringComparison.Ordinal);
        Assert.Contains("Feature 1 ", issue.Message, StringComparison.Ordinal);
        Assert.Null(result.Layout);
    }

    [Theory]
    [MemberData(nameof(MapsWithoutPropertiesObject))]
    public void FeatureWithoutPropertiesObject_IsReportedAsAParseFailureNamingItsFeature(string map)
    {
        var document = AirportMapDocument.Read(map);

        AirportMapValidationResult result = AirportMapValidation.Run(document, "OAK", "OAK", TestLayoutInputs.For("OAK", null));

        AirportMapIssue issue = Assert.Single(result.Issues);
        Assert.Equal("parse-failure", issue.Code);
        Assert.Equal(0, issue.FeatureIndex);
        Assert.Contains("properties", issue.Message, StringComparison.Ordinal);
        Assert.Contains("Feature 1 ", issue.Message, StringComparison.Ordinal);
        Assert.Null(result.Layout);
    }

    public static TheoryData<string> MapsWithoutPropertiesObject()
    {
        var data = new TheoryData<string> { NoPropertiesMap, StringPropertiesMap };
        return data;
    }

    [Fact]
    public void NonIntegerStandHeading_IsReportedAsAParseFailureInsteadOfThrown()
    {
        AirportMapDocument document = MapEdits.SetProperty(Oak(), Stand25Index, "heading", JsonValue.Create(90.5));

        AirportMapValidationResult result = AirportMapValidation.Run(document, "OAK", "OAK", TestLayoutInputs.For("OAK", null));

        AirportMapIssue issue = Assert.Single(result.Issues);
        Assert.Equal("parse-failure", issue.Code);
        Assert.Null(result.Layout);
    }

    [Fact]
    public void RunwayNameTooLong_IsReportedAsAParseFailureInsteadOfThrown()
    {
        AirportMapDocument oak = Oak();
        MapPosition threshold = oak.Features[Stand25Index].Coordinates[0];
        MapPosition far = new(threshold.Lon, threshold.Lat + 0.01);
        MapFeature runway = MapEdits.NewFeature(oak, "runway", "12345678901234567890", [threshold, far]);
        AirportMapDocument document = MapEdits.AddFeature(oak, runway, null);

        AirportMapValidationResult result = AirportMapValidation.Run(document, "OAK", "OAK", TestLayoutInputs.For("OAK", null));

        AirportMapIssue issue = Assert.Single(result.Issues);
        Assert.Equal("parse-failure", issue.Code);
        Assert.Null(result.Layout);
    }

    // Two disconnected taxiways: TWYA carries stand P1 and the larger graph, TWYB only stand P2, so P2's edges reach no more
    // than its own island.
    private const string TwoIslandsMap = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "taxiway", "name": "TWYA" },
              "geometry": {
                "type": "LineString",
                "coordinates": [[-122.2000, 37.7000], [-122.2010, 37.7005], [-122.2020, 37.7010], [-122.2030, 37.7015]]
              }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "P1" },
              "geometry": { "type": "Point", "coordinates": [-122.2010, 37.70055] }
            },
            {
              "type": "Feature",
              "properties": { "type": "taxiway", "name": "TWYB" },
              "geometry": { "type": "LineString", "coordinates": [[-122.2100, 37.7100], [-122.2110, 37.7105]] }
            },
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "P2" },
              "geometry": { "type": "Point", "coordinates": [-122.2100, 37.71005] }
            }
          ]
        }
        """;

    private const string StringGeometryMap = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "X" },
              "geometry": "Point"
            }
          ]
        }
        """;

    private const string FeatureWithoutGeometryMap = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": { "type": "parking", "name": "X" }
            }
          ]
        }
        """;

    private const string NoPropertiesMap = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "geometry": { "type": "Point", "coordinates": [1.0, 2.0] }
            }
          ]
        }
        """;

    private const string StringPropertiesMap = """
        {
          "type": "FeatureCollection",
          "features": [
            {
              "type": "Feature",
              "properties": "x",
              "geometry": { "type": "Point", "coordinates": [1.0, 2.0] }
            }
          ]
        }
        """;

    [Fact]
    public void ResultCarriesFilletReport()
    {
        AirportMapValidationResult result = AirportMapValidation.Run(Oak(), "OAK", "OAK", TestLayoutInputs.For("OAK", null));

        Assert.NotEmpty(result.Fillets.Corners);
        Assert.Contains(result.Fillets.Corners, c => c.Outcome == FilletCornerOutcome.Built);
    }

    [Fact]
    public void SuppressOverride_ShowsSuppressedCornerWithItsOverrideIndex()
    {
        LayoutInputs inputs = TestLayoutInputs.For("OAK", null);
        FilletCornerReport built = FirstBuiltCorner(inputs);

        AirportMapValidationResult result = AirportMapValidation.Run(
            Oak(),
            "OAK",
            "OAK",
            inputs with
            {
                CornerFillets = new CornerFilletOverrides([SuppressOf(built)]),
            }
        );

        FilletCornerReport row = Assert.Single(result.Fillets.Corners, c => IsSameCorner(c, built));
        Assert.Equal(
            (FilletCornerOutcome.Skipped, FilletSkipReason.Suppressed, 0),
            (row.Outcome, row.SkipReason!.Value, row.AppliedOverrideIndex!.Value)
        );
    }

    [Fact]
    public void MovedApexOverride_IsOrphaned()
    {
        LayoutInputs inputs = TestLayoutInputs.For("OAK", null);
        FilletCornerReport built = FirstBuiltCorner(inputs);
        CornerFilletOverride moved = SuppressOf(built) with { ApexLat = built.ApexLat + (50.0 / GeoMath.FeetPerNm / 60.0) };

        AirportMapValidationResult result = AirportMapValidation.Run(
            Oak(),
            "OAK",
            "OAK",
            inputs with
            {
                CornerFillets = new CornerFilletOverrides([moved]),
            }
        );

        Assert.Equal(FilletOverrideMatch.Orphaned, Assert.Single(result.Fillets.Overrides).Match);
        Assert.DoesNotContain(result.Fillets.Corners, c => c.AppliedOverrideIndex is not null);
    }

    private static FilletCornerReport FirstBuiltCorner(LayoutInputs inputs) =>
        AirportMapValidation.Run(Oak(), "OAK", "OAK", inputs).Fillets.Corners.First(c => c.Outcome == FilletCornerOutcome.Built);

    // A suppress override keyed on the corner's apex, taxiway names and arm bearings.
    private static CornerFilletOverride SuppressOf(FilletCornerReport corner) =>
        new(
            corner.ApexLat,
            corner.ApexLon,
            corner.TaxiwayA!.Trim().ToUpperInvariant(),
            corner.TaxiwayB!.Trim().ToUpperInvariant(),
            corner.BearingA!.Value,
            corner.BearingB!.Value,
            Suppress: true,
            RadiusFt: null,
            Force: false,
            TangentAFt: null,
            TangentBFt: null
        );

    private static bool IsSameCorner(FilletCornerReport row, FilletCornerReport corner) =>
        (row.ApexLat == corner.ApexLat)
        && (row.ApexLon == corner.ApexLon)
        && (row.TaxiwayA == corner.TaxiwayA)
        && (row.TaxiwayB == corner.TaxiwayB)
        && (row.BearingA == corner.BearingA)
        && (row.BearingB == corner.BearingB);

    private static AirportMapDocument Oak() => AirportMapDocument.Read(File.ReadAllText(OakPath));

    // Stand 25 moved north by 0.2 nm: past the parser's 0.15 nm parking connector range, so it keeps no edge.
    private static MapPosition MovedOffTheGraph(AirportMapDocument document)
    {
        MapPosition stand = document.Features[Stand25Index].Coordinates[0];
        return new MapPosition(stand.Lon, stand.Lat + (0.2 / 60.0));
    }

    private static bool IsAt(GroundNode node, MapPosition at) => (node.Position.Lat == at.Lat) && (node.Position.Lon == at.Lon);
}
