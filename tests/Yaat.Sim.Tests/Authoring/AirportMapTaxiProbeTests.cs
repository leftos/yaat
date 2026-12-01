using Xunit;
using Yaat.Sim.Authoring.AirportMap;
using Yaat.Sim.Data.Airport;

namespace Yaat.Sim.Tests.Authoring;

/// <summary>
/// <see cref="AirportMapTaxiProbe"/> on the committed OAK map: two stands the taxiways join give the layout's node ids in
/// taxi order, and a stand the map no longer joins to a taxiway has no route at all.
/// </summary>
public class AirportMapTaxiProbeTests
{
    private static readonly string OakPath = Path.Combine(AppContext.BaseDirectory, "TestData", "oak.geojson");

    public AirportMapTaxiProbeTests() => TestVnasData.EnsureInitialized();

    [Fact]
    public void ARouteBetweenTwoOakStands_IsTheLayoutsNodeIdsInTaxiOrder()
    {
        AirportGroundLayout layout = Layout(Oak());
        GroundNode from = Parking(layout, "GA1");
        GroundNode to = Parking(layout, "A");

        AirportMapTaxiProbeRoute? route = Route(layout, from.Id, to.Id);

        Assert.NotNull(route);
        Assert.Equal(from.Id, route.NodeIds[0]);
        Assert.Equal(to.Id, route.NodeIds[^1]);
        Assert.True(route.NodeIds.Count > 2);
        for (int index = 1; index < route.NodeIds.Count; index++)
        {
            int previous = route.NodeIds[index - 1];
            int next = route.NodeIds[index];
            Assert.True(Joined(layout, previous, next), $"#{previous} and #{next} are not joined");
        }
    }

    [Fact]
    public void Route_GA1ToA_CarriesTaxiwaysHoldShortsAndLength()
    {
        AirportGroundLayout layout = Layout(Oak());
        GroundNode from = Parking(layout, "GA1");
        GroundNode to = Parking(layout, "A");

        AirportMapTaxiProbeRoute route = Assert.IsType<AirportMapTaxiProbeRoute>(Route(layout, from.Id, to.Id));

        Assert.NotEmpty(route.Taxiways);
        for (int index = 1; index < route.Taxiways.Count; index++)
        {
            Assert.NotEqual(route.Taxiways[index - 1], route.Taxiways[index]);
        }

        TaxiRoute expected = Assert.IsType<TaxiRoute>(
            TaxiPathfinder.FindRoute(layout, from.Id, to.Id, AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large)
        );

        Assert.True(route.LengthFt > 0);
        Assert.Equal(expected.TotalDistanceNm * GeoMath.FeetPerNm, route.LengthFt, 1e-6);
    }

    [Fact]
    public void AStandTheMapNoLongerJoinsToATaxiway_HasNoRoute_WhileTheOtherStandsStillRoute()
    {
        AirportMapDocument document = Oak();
        AirportGroundLayout clean = Layout(document);
        GroundNode other = FirstReachableOther(clean, Parking(clean, "A"), Parking(clean, "GA1"));

        // GA1 moved past the parser's connector range through the map's own edit API: its connector is not built, and no
        // other edge of the graph moves.
        GroundNode ga1 = Parking(clean, "GA1");
        MapPosition away = new(ga1.Position.Lon, ga1.Position.Lat + (0.2 / 60.0));
        AirportGroundLayout cut = Layout(MapEdits.MoveVertex(document, ParkingFeature(document, "GA1"), 0, away));
        Assert.Empty(Parking(cut, "GA1").Edges);

        Assert.Null(Route(cut, Parking(cut, "GA1").Id, Parking(cut, "A").Id));
        Assert.NotNull(Route(cut, Parking(cut, "A").Id, Parking(cut, other.Name!).Id));
    }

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

    private static bool Joined(AirportGroundLayout layout, int from, int to) =>
        layout.Nodes[from].Edges.Any(edge => (edge.Nodes[0].Id == to) || (edge.Nodes[1].Id == to));

    private static AirportMapTaxiProbeRoute? Route(AirportGroundLayout layout, int from, int to) =>
        AirportMapTaxiProbe.Route(layout, from, to, AircraftCategory.Jet, WakeTurbulenceData.WakeClass.Large);

    // The first stand, by id, the given stand routes to on the untouched map: the positive control the cut leaves alone.
    private static GroundNode FirstReachableOther(AirportGroundLayout layout, GroundNode from, GroundNode not)
    {
        IEnumerable<GroundNode> candidates = layout
            .Nodes.Values.Where(node => (node.Type == GroundNodeType.Parking) && (node.Id != from.Id) && (node.Id != not.Id))
            .OrderBy(node => node.Id);
        foreach (GroundNode candidate in candidates)
        {
            if (Route(layout, from.Id, candidate.Id) is not null)
            {
                return candidate;
            }
        }

        throw new InvalidOperationException($"No stand other than {not.Name} routes from {from.Name}");
    }

    private static int ParkingFeature(AirportMapDocument document, string name)
    {
        for (int index = 0; index < document.Features.Count; index++)
        {
            MapFeature feature = document.Features[index];
            if ((feature.FeatureType == "parking") && string.Equals(NameOf(feature), name, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        throw new InvalidOperationException($"No parking {name} in the OAK map");
    }

    private static string? NameOf(MapFeature feature) => feature.CloneProperties()?["name"]?.GetValue<string>();

    private static AirportMapDocument Oak() => AirportMapDocument.Read(File.ReadAllText(OakPath));
}
