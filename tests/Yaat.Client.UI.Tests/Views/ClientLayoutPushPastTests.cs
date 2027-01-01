using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The layout the client rebuilds from the server's gives the same points to push back past as the server's own, so a menu
/// row's distance is the tow the simulation flies.
/// </summary>
public class ClientLayoutPushPastTests(ITestOutputHelper output)
{
    private const double DistanceToleranceFt = 1.0;
    private const string Narrowbody = "B738";
    private const string LightAircraft = "C172";

    [AvaloniaTheory]
    [InlineData("SFO")]
    [InlineData("OAK")]
    public void TheRebuiltLayout_GivesTheServersOffers(string airport)
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout server = ServerLayout(airport);
        var main = new MainViewModel(new FakeFilePickerService());
        main.Ground.SetLayoutForTesting(MenuGoldenFixtures.ToGroundLayoutDto(server));
        AirportGroundLayout client = main.Ground.DomainLayout ?? throw new InvalidOperationException($"the client has no {airport} layout");
        int compared = 0;

        foreach ((string pose, PushPastStance stance) in (airport == "SFO") ? SanFranciscoPoses(server) : OaklandPoses(server))
        {
            PushPastOffers? expected = GroundCommandHandler.FindPushPastOffers(server, stance);
            PushPastOffers? actual = GroundCommandHandler.FindPushPastOffers(client, stance);

            Assert.NotNull(expected);
            Assert.NotNull(actual);
            output.WriteLine($"{pose}: {string.Join(", ", expected.Offers.Select(o => $"{o.Command} {o.DistanceFt:F0} ft"))}");
            Assert.Equal((expected.Taxiway, expected.FacingWord), (actual.Taxiway, actual.FacingWord));
            Assert.Equal(expected.Offers.Select(Words), actual.Offers.Select(Words));
            Assert.All(
                expected.Offers.Zip(actual.Offers),
                pair =>
                    Assert.InRange(pair.Second.DistanceFt, pair.First.DistanceFt - DistanceToleranceFt, pair.First.DistanceFt + DistanceToleranceFt)
            );
            compared += expected.Offers.Count;
        }

        Assert.NotEqual(0, compared);
    }

    /// <summary>What a menu row says of an offer beside its distance.</summary>
    private static (string Label, string Command, string? EndFacing, string InClearanceOf) Words(PushPastOffer offer) =>
        (offer.Label, offer.Command, offer.EndFacingWord, string.Join(' ', offer.InClearanceOf));

    /// <summary>The airport as the server builds it: real runway widths, its sidecar entries and, where committed, its tower-cab map.</summary>
    private static AirportGroundLayout ServerLayout(string airport)
    {
        string testData = Path.Combine(AppContext.BaseDirectory, "TestData");
        string file = $"{airport.ToLowerInvariant()}.geojson";
        string mapPath = Path.Combine(testData, "TowerCabMaps", file);
        AirportSidecarCatalog catalog = NavigationDatabase.Instance.AirportSidecars;
        return GeoJsonParser.Parse(
            airport,
            File.ReadAllText(Path.Combine(testData, file)),
            airport,
            new LayoutInputs(
                catalog.GetStandLeadIns(airport),
                File.Exists(mapPath) ? TowerCabVideoMap.Read(File.ReadAllText(mapPath)) : null,
                SpotEdges: catalog.GetSpotEdges(airport),
                CornerFillets: catalog.GetCornerFillets(airport),
                Helipads: catalog.GetHelipads(airport)
            ),
            FilletMode.Standard
        );
    }

    private static List<(string Name, PushPastStance Stance)> OaklandPoses(AirportGroundLayout layout) =>
        [
            ("B, nose southwest", Between(layout.Nodes[10], layout.Nodes[160], LightAircraft)),
            ("A before A8RS", Between(layout.Nodes[6], layout.Nodes[5], Narrowbody)),
        ];

    /// <summary>On A, B, Z and L, and on F short of, over and past runway 1L/19R, nose toward the runway's far side.</summary>
    private static List<(string Name, PushPastStance Stance)> SanFranciscoPoses(AirportGroundLayout layout)
    {
        List<GroundNode> bars =
        [
            .. layout.Nodes.Values.Where(n =>
                (n.Type == GroundNodeType.RunwayHoldShort)
                && (n.RunwayId is { } id)
                && id.Contains("1L")
                && n.Edges.OfType<GroundEdge>().Any(e => e.MatchesTaxiway("F"))
            ),
        ];
        Assert.Equal(2, bars.Count);
        var poses = new List<(string Name, PushPastStance Stance)>
        {
            ("A, nose south", Between(Junction(layout, "A", "BC"), Junction(layout, "A", "AY2"), Narrowbody)),
            ("A, nose west", Between(Junction(layout, "A", "T7A"), Junction(layout, "A", "K"), Narrowbody)),
            ("B at B5, nose southwest", Between(layout.Nodes[117], layout.Nodes[116], Narrowbody)),
            ("Z before its bend", Between(layout.Nodes[638], layout.Nodes[639], Narrowbody)),
            ("L past L2", Between(layout.Nodes[316], layout.Nodes[317], Narrowbody)),
            ("F over the runway", Between(bars[0], bars[1], Narrowbody) with { Holds = false }),
        };
        foreach ((GroundNode at, GroundNode other) in new[] { (bars[0], bars[1]), (bars[1], bars[0]) })
        {
            poses.Add(($"F at bar {at.Id}, nose to the runway", new PushPastStance(at.Position, Toward(at, other), Narrowbody, true)));
            poses.Add(($"F at bar {at.Id}, past the runway", new PushPastStance(at.Position, Toward(other, at), Narrowbody, true)));
        }

        return poses;
    }

    private static PushPastStance Between(GroundNode behind, GroundNode ahead, string aircraftType)
    {
        TrueHeading heading = Toward(behind, ahead);
        double halfNm = GeoMath.DistanceNm(behind.Position, ahead.Position) / 2.0;
        return new PushPastStance(GeoMath.ProjectPoint(behind.Position, heading, halfNm), heading, aircraftType, true);
    }

    private static TrueHeading Toward(GroundNode from, GroundNode to) => new(GeoMath.BearingTo(from.Position, to.Position));

    private static GroundNode Junction(AirportGroundLayout layout, string taxiway, string other) =>
        layout.FindStraightIntersectionNodes(taxiway, other).FirstOrDefault()
        ?? throw new InvalidOperationException($"{taxiway} and {other} do not meet");
}
