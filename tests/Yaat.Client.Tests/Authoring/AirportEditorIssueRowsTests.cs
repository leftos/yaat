using Xunit;
using Yaat.Client.ViewModels.Authoring;
using Yaat.Sim;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Client.Tests.Authoring;

/// <summary>Which words an issue row takes for each validator code, and that the issue's values stand in them.</summary>
public class AirportEditorIssueRowsTests
{
    private const string Raw = "validator text #7";

    [Theory]
    [InlineData("arc-missing-node")]
    [InlineData("arc-stale-node-ref")]
    [InlineData("edge-missing-node")]
    [InlineData("edge-stale-node-ref")]
    public void ABrokenBuild_NamesTheTaxiwayAndAsksForAReport(string code)
    {
        string text = RowText(new AirportMapIssue(code, Raw, null) { TaxiwayName = "B7" });

        Assert.Contains("B7", text, StringComparison.Ordinal);
        Assert.Contains("report", text, StringComparison.Ordinal);
        Assert.DoesNotContain("#7", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("B7", "Taxiway B7")]
    [InlineData("RWY10L/28R", "Runway 10L/28R")]
    [InlineData("RWY10L/28R:link", "Runway 10L/28R")]
    [InlineData("RAMP", "The apron")]
    [InlineData("A - B", "Taxiways A and B")]
    [InlineData("H - RWY01L/19R", "Taxiway H and runway 01L/19R")]
    [InlineData("RWY10L/28R - RWY01L/19R", "Runways 10L/28R and 01L/19R")]
    [InlineData("RAMP - A", "The apron and taxiway A")]
    public void ARowLeadsWithWhatTheEdgeNameIs(string name, string lead)
    {
        string text = RowText(new AirportMapIssue("self-loop-edge", Raw, null) { TaxiwayName = name });

        Assert.StartsWith(lead + ": ", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("B7", "built taxiway B7 wrongly")]
    [InlineData("RAMP", "built the apron wrongly")]
    [InlineData("RWY10L/28R", "built runway 10L/28R wrongly")]
    [InlineData("", "built a taxiway wrongly")]
    public void InTheMiddleOfASentence_TheLeadStartsInLowerCase(string name, string expected)
    {
        string text = RowText(new AirportMapIssue("edge-stale-node-ref", Raw, null) { TaxiwayName = name });

        Assert.Contains(expected, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("arc-tangent-misaligned", "The rounded corner ")]
    [InlineData("arc-degenerate-radius", "The corner turns ")]
    [InlineData("self-loop-edge", "A segment ")]
    [InlineData("self-loop-arc", "A rounded corner ")]
    public void WithNoEdgeName_TheSentenceHasNoLead(string code, string opening)
    {
        string text = RowText(
            new AirportMapIssue(code, Raw, null)
            {
                TaxiwayName = "",
                AngleDeg = 40,
                RadiusFt = 3,
            }
        );

        Assert.StartsWith(opening, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("arc-missing-node", false)]
    [InlineData("edge-missing-node", false)]
    [InlineData("arc-stale-node-ref", true)]
    [InlineData("edge-stale-node-ref", true)]
    public void OnlyARowWithAPlaceSaysHere(string code, bool hasPlace)
    {
        string text = RowText(new AirportMapIssue(code, Raw, null) { TaxiwayName = "B7" });

        Assert.Equal(hasPlace, text.Contains(" here", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("B7, the apron, A: ", "B7", "RAMP", "RWY10L/28R:link", "A - B7")]
    [InlineData("H, runway 01L/19R: ", "H - RWY01L/19R", "H")]
    [InlineData("The apron, C: ", "RAMP", "C")]
    [InlineData("Runway 01L/19R, rmp2: ", "RWY01L/19R", "rmp2")]
    [InlineData("rmp2: ", "rmp2")]
    [InlineData("3 points ", "RWY10L/28R:link")]
    public void ADisconnectedSubgraph_NamesEachThingOnce(string opening, params string[] names)
    {
        string text = RowText(new AirportMapIssue("disconnected-subgraph", Raw, null) { TaxiwayNames = names, NodeCount = 3 });

        Assert.StartsWith(opening, text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("arc-tangent-misaligned", 23, null, "23°")]
    [InlineData("arc-degenerate-radius", 87, 3, "87°")]
    [InlineData("arc-degenerate-radius", 87, 3, "3 ft")]
    [InlineData("self-loop-edge", null, null, "segment")]
    [InlineData("self-loop-arc", null, null, "rounded corner")]
    public void ATaxiwayIssue_CarriesItsNameAndValues(string code, int? angle, int? radius, string expected)
    {
        string text = RowText(
            new AirportMapIssue(code, Raw, null)
            {
                TaxiwayName = "B7",
                AngleDeg = angle,
                RadiusFt = radius,
            }
        );

        Assert.Contains("B7", text, StringComparison.Ordinal);
        Assert.Contains(expected, text, StringComparison.Ordinal);
        Assert.DoesNotContain("#7", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1, "1 point ")]
    [InlineData(12, "12 points ")]
    public void ADisconnectedSubgraph_CountsItsPointsAndNamesItsTaxiways(int count, string expected)
    {
        string text = RowText(new AirportMapIssue("disconnected-subgraph", Raw, null) { TaxiwayNames = ["B7", "C"], NodeCount = count });

        Assert.StartsWith("B7, C: " + expected, text, StringComparison.Ordinal);
    }

    [Fact]
    public void ADisconnectedSubgraphWithNoTaxiwayName_OpensWithItsCount()
    {
        string text = RowText(new AirportMapIssue("disconnected-subgraph", Raw, null) { TaxiwayNames = [], NodeCount = 3 });

        Assert.StartsWith("3 points ", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(GroundNodeType.Parking, "Stand")]
    [InlineData(GroundNodeType.Spot, "Spot")]
    [InlineData(GroundNodeType.Helipad, "Helipad")]
    public void AnOrphanNodeWithAName_ReadsAsItsFeature(GroundNodeType type, string word)
    {
        string named = OrphanText(type, "N42");
        string unnamed = OrphanText(type, null);

        Assert.StartsWith(word + " N42 ", named, StringComparison.Ordinal);
        Assert.NotEqual(named, unnamed);
        Assert.DoesNotContain("#7", unnamed, StringComparison.Ordinal);
    }

    [Fact]
    public void AnOrphanNodeThatIsNoStand_ReadsAsAnUnnamedPoint() =>
        Assert.Equal(OrphanText(GroundNodeType.Spot, null), OrphanText(GroundNodeType.RunwayHoldShort, "28R"));

    [Theory]
    [InlineData(GroundNodeType.Parking, "stand")]
    [InlineData(GroundNodeType.Spot, "spot")]
    [InlineData(GroundNodeType.Helipad, "helipad")]
    public void ADisconnectedStand_TakesTheOrphansWordsWhenNamed_AndItsTypeWhenNot(GroundNodeType type, string word)
    {
        Assert.Equal(OrphanText(type, "N42"), StandText(type, "N42"));
        string unnamed = StandText(type, null);

        Assert.Contains(" " + word + " ", unnamed, StringComparison.Ordinal);
        Assert.DoesNotContain("#7", unnamed, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownCode_KeepsTheIssuesOwnMessage() => Assert.Equal(Raw, RowText(new AirportMapIssue("new-check", Raw, null)));

    private static string RowText(AirportMapIssue issue) =>
        Assert.Single(AirportEditorIssueRows.Build(new AirportMapValidationResult(null, [issue]))).Text;

    private static string OrphanText(GroundNodeType type, string? name)
    {
        var issue = new AirportMapIssue("orphan-node", Raw, null) { NodeIds = [7] };
        return Assert.Single(AirportEditorIssueRows.Build(new AirportMapValidationResult(LayoutWith(Node(type, name)), [issue]))).Text;
    }

    private static string StandText(GroundNodeType type, string? name)
    {
        GroundNode stand = Node(type, name);
        var result = new AirportMapValidationResult(LayoutWith(stand), []) { DisconnectedStands = [stand] };
        return Assert.Single(AirportEditorIssueRows.Build(result)).Text;
    }

    private static GroundNode Node(GroundNodeType type, string? name) =>
        new()
        {
            Id = 7,
            Position = new LatLon(37.7, -122.2),
            Type = type,
            Name = name,
        };

    private static AirportGroundLayout LayoutWith(GroundNode node) =>
        new()
        {
            AirportId = "OAK",
            Nodes = new Dictionary<int, GroundNode> { [node.Id] = node },
        };
}
