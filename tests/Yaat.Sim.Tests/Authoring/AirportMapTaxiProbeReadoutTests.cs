using Xunit;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="AirportMapTaxiProbeReadout"/> on the committed OAK map: the panel's words for a node, a hold-short, a
/// route's length and taxiways, and the message a route that finds no taxiway shows.
/// </summary>
public class AirportMapTaxiProbeReadoutTests
{
    private static readonly string OakPath = Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson");

    // A north-field stand and a south-field cargo stand: the route between them crosses a runway.
    private const string CrossingFrom = "KAI1";

    private const string CrossingTo = "FDX1";

    public AirportMapTaxiProbeReadoutTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void NodeLabel_Parking_IsStandAndName()
    {
        AirportGroundLayout layout = Layout(Oak());

        Assert.Equal("Stand GA1", AirportMapTaxiProbeReadout.NodeLabel(layout, Parking(layout, "GA1").Id));
    }

    [Fact]
    public void NodeLabel_RunwayHoldShortNode_NamesRunwayAndTaxiway()
    {
        AirportGroundLayout layout = Layout(Oak());
        GroundNode node = layout.Nodes.Values.Where(node => node.Type == GroundNodeType.RunwayHoldShort).OrderBy(node => node.Id).First();

        string label = AirportMapTaxiProbeReadout.NodeLabel(layout, node.Id);

        Assert.StartsWith("Rwy ", label);
        Assert.Contains(" hold short at ", label);
    }

    [Fact]
    public void NodeLabel_PlainIntersection_JoinsTaxiwayNames()
    {
        AirportGroundLayout layout = Layout(Oak());
        AirportMapTaxiProbeRoute route = Route(layout, Parking(layout, CrossingFrom).Id, Parking(layout, CrossingTo).Id);
        int node = route.NodeIds.First(id => layout.Nodes[id].Type == GroundNodeType.TaxiwayIntersection);

        Assert.Equal("C/RAMP", AirportMapTaxiProbeReadout.NodeLabel(layout, node));
    }

    [Fact]
    public void HoldShortLabel_OnARouteCrossingARunway_IsExact()
    {
        AirportGroundLayout layout = Layout(Oak());
        AirportMapTaxiProbeRoute route = Route(layout, Parking(layout, CrossingFrom).Id, Parking(layout, CrossingTo).Id);

        string[] labels = [.. route.HoldShorts.Select(hold => AirportMapTaxiProbeReadout.HoldShortLabel(route, hold, layout))];

        Assert.Equal(["Rwy 28R/10L at B", "Rwy 28L/10R at B"], labels);
    }

    [Fact]
    public void HoldShortLabel_BlankRunwayTarget_DoesNotRepeat()
    {
        AirportGroundLayout layout = Layout(Oak());
        AirportMapTaxiProbeRoute route = Route(layout, Parking(layout, CrossingFrom).Id, Parking(layout, CrossingTo).Id);
        HoldShortPoint crossing = route.HoldShorts.First(hold => hold.Reason == HoldShortReason.RunwayCrossing);
        GroundNode node = layout.Nodes[crossing.NodeId];
        Assert.NotNull(node.RunwayId);
        string named = AirportMapTaxiProbeReadout.HoldShortLabel(route, crossing, layout);
        string taxiway = named[(named.LastIndexOf(" at ", StringComparison.Ordinal) + 4)..];

        string blank = AirportMapTaxiProbeReadout.HoldShortLabel(route, Blank(crossing), layout);

        Assert.Equal($"Rwy {node.RunwayId} at {taxiway}", blank);

        // A node with no runway reads as its own label: no "Rwy " prefix and no second " at {taxiway}".
        int intersection = route.NodeIds.First(id => layout.Nodes[id].Type == GroundNodeType.TaxiwayIntersection);
        var noRunway = new HoldShortPoint
        {
            NodeId = intersection,
            Reason = HoldShortReason.RunwayCrossing,
            TargetName = " ",
        };

        Assert.Equal(AirportMapTaxiProbeReadout.NodeLabel(layout, intersection), AirportMapTaxiProbeReadout.HoldShortLabel(route, noRunway, layout));
    }

    [Theory]
    [InlineData(6840.4, "6,840 ft")]
    [InlineData(0, "0 ft")]
    public void LengthText_RoundsAndGroups(double lengthFt, string expected) =>
        Assert.Equal(expected, AirportMapTaxiProbeReadout.LengthText(lengthFt));

    [Fact]
    public void NotFoundText_IsExact()
    {
        Assert.Equal(
            "No route from Stand GA1 to Stand A: no taxiway reaches it with the shipped config",
            AirportMapTaxiProbeReadout.NotFoundText("Stand GA1", "Stand A")
        );
    }

    [Fact]
    public void TaxiwaysText_JoinsWithSpaces()
    {
        AirportGroundLayout layout = Layout(Oak());
        AirportMapTaxiProbeRoute route = Route(layout, Parking(layout, "GA1").Id, Parking(layout, "A").Id);

        Assert.Equal(string.Join(" ", route.Taxiways), AirportMapTaxiProbeReadout.TaxiwaysText(route));
    }

    private static AirportMapTaxiProbeRoute Route(AirportGroundLayout layout, int from, int to) =>
        Assert.IsType<AirportMapTaxiProbeRoute>(
            AirportMapTaxiProbe.Route(layout, from, to, AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large)
        );

    private static HoldShortPoint Blank(HoldShortPoint hold) =>
        new()
        {
            NodeId = hold.NodeId,
            Reason = hold.Reason,
            TargetName = "",
        };

    private static AirportGroundLayout Layout(AirportMapDocument document)
    {
        AirportMapValidationResult result = AirportMapValidation.Run(document, "OAK", "OAK", TestLayoutInputs.For("OAK", null));
        Assert.NotNull(result.Layout);
        return result.Layout;
    }

    private static GroundNode Parking(AirportGroundLayout layout, string name)
    {
        GroundNode? node = layout.FindParkingByName(name);
        Assert.NotNull(node);
        return node;
    }

    private static AirportMapDocument Oak() => AirportMapDocument.Read(File.ReadAllText(OakPath));
}
