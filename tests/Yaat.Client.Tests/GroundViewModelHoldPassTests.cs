using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.ViewModels;
using Yaat.Sim;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests;

/// <summary>
/// What the Ground View offers and draws on a route that passes 28R's hold line on G twice, on the real KOAK layout: out over it
/// leaving the runway, then back over it to cross. The line holds only on the way back, so every stop there is at the second pass.
/// </summary>
public class GroundViewModelHoldPassTests(ITestOutputHelper output)
{
    /// <summary>A C172 on 28R at G, taxiing <c>G C G</c> to 28L, with its route and 28R's line on G.</summary>
    private sealed record BackOverTheLine(GroundViewModel Vm, AircraftModel Ac, TaxiRoute Route, HoldShortPoint Line)
    {
        public int Exit => Route.Segments.FindIndex(s => s.ToNodeId == Line.NodeId);

        public int Entry => Route.Segments.FindLastIndex(s => s.ToNodeId == Line.NodeId);
    }

    private BackOverTheLine OnTheWayOut()
    {
        AirportGroundLayout layout = LoadOak();
        GroundNode onRunway = OnRunwayAtG(layout);
        var ac = new AircraftModel
        {
            Callsign = "ARR1",
            AircraftType = "C172",
            Position = onRunway.Position,
            Heading = new TrueHeading(GeoMath.BearingTo(onRunway.Position, NorthBarOnG(layout).Position)),
            CurrentPhase = "Taxiing",
            CurrentTaxiway = "G",
            TaxiRoute = "G C G",
            AssignedRunway = "28L",
            HasActiveTaxiRoute = true,
            IsOnGround = true,
        };
        GroundViewModel vm = ViewModel(layout);
        TaxiRoute route = Assert.IsType<TaxiRoute>(vm.ResolveRemainingRoute(ac));
        Print(route);
        HoldShortPoint line = Assert.Single(route.HoldShortPoints, h => h.ExemptFromNodeId is not null);
        var staged = new BackOverTheLine(vm, ac, route, line);
        Assert.Equal(NorthBarOnG(layout).Id, line.NodeId);
        Assert.True(staged.Exit < staged.Entry, "the route does not pass the line twice");
        return staged;
    }

    [Fact]
    public void CrossingVariants_HoldShortVariantEndsAtTheSecondPass()
    {
        BackOverTheLine staged = OnTheWayOut();

        List<(string Label, string Command, TaxiRoute Preview)> variants = GroundViewModel.BuildTaxiCrossingVariants(staged.Route, null, null);

        AssertPreviewsGrow(variants.Select(v => v.Preview));
        Assert.Equal(staged.Entry + 1, variants[0].Preview.Segments.Count);
    }

    [Fact]
    public void DestinationVariants_HoldShortVariantsEndAtTheSecondPass()
    {
        BackOverTheLine staged = OnTheWayOut();

        List<(string Label, string Command, TaxiRoute Preview)?> variants = GroundViewModel.BuildTaxiDestVariants(staged.Route, "28L", null);

        int separator = variants.IndexOf(null);
        Assert.Equal(staged.Entry + 1, variants[0]?.Preview.Segments.Count);
        Assert.Equal(staged.Entry + 1, variants[separator + 1]?.Preview.Segments.Count);
    }

    /// <summary>The "Hold short of" row for 28R is the second pass, where a cut at the line ends too.</summary>
    [Fact]
    public void HoldShortLadder_OffersTheSecondPassOnly()
    {
        BackOverTheLine staged = OnTheWayOut();

        IReadOnlyList<HoldShortChoice> rows = staged.Vm.GetHoldShortMenu(staged.Ac).Rows;

        HoldShortChoice row = Assert.Single(rows, r => r.Label.Badge == HoldShortChoice.RunwayBadge);
        Assert.Equal(staged.Entry + 1, row.Preview.Segments.Count);
        Assert.Equal(staged.Route.TruncateAt(staged.Line.NodeId).Segments.Count, row.Preview.Segments.Count);
        Assert.DoesNotContain(rows, r => r.Preview.Segments.Count == staged.Exit + 1);
    }

    /// <summary>
    /// A route drawn off 28R at G, up to 15/33's bar on D and back over 28R on G: the legs drawn one by one know nothing of each
    /// other, yet the crossing variants come in the order the route holds, 28R's last, and its stop is on the way back.
    /// </summary>
    [Fact]
    public void DrawnRoute_CrossingVariantsComeInTheOrderTheRouteHolds()
    {
        AirportGroundLayout layout = LoadOak();
        GroundNode north = NorthBarOnG(layout);
        GroundNode onRunway = OnRunwayAtG(layout);
        GroundNode south = Bars(layout, "28R", "G").Single(n => n.Id != north.Id);
        GroundViewModel vm = ViewModel(layout);
        vm.StartDrawRoute(
            new AircraftModel
            {
                Callsign = "ARR1",
                AircraftType = "C172",
                Position = onRunway.Position,
            }
        );
        GroundNode bar33 = Assert.Single(Bars(layout, "33", "D"));
        GroundNode offRunway = north.Edges.Select(e => e.OtherNode(north)).MaxBy(n => GeoMath.DistanceNm(n.Position, onRunway.Position))!;
        Assert.True(vm.AddDrawWaypoint(offRunway.Id));
        Assert.True(vm.AddDrawWaypoint(bar33.Id));
        Assert.True(vm.AddDrawWaypoint(offRunway.Id));
        Assert.True(vm.AddDrawWaypoint(south.Id));
        TaxiRoute drawn = Assert.IsType<TaxiRoute>(vm.DrawnRoutePreview);
        Print(drawn);
        Assert.Equal(2, drawn.Segments.Count(s => s.ToNodeId == north.Id));

        List<(string Label, string Command, TaxiRoute Preview)> variants = GroundViewModel.BuildTaxiCrossingVariants(drawn, null, null);

        output.WriteLine(string.Join(" | ", variants.Select(v => $"{v.Label}: {v.Preview.Segments.Count}")));
        Assert.True(variants.Count > 2, "the drawn route holds at only one runway");
        AssertPreviewsGrow(variants.Select(v => v.Preview));
        Assert.Equal(drawn.Segments.FindLastIndex(s => s.ToNodeId == north.Id) + 1, variants[^2].Preview.Segments.Count);
    }

    private static void AssertPreviewsGrow(IEnumerable<TaxiRoute> previews)
    {
        List<int> lengths = [.. previews.Select(p => p.Segments.Count)];
        Assert.Equal(lengths.Order(), lengths);
    }

    private void Print(TaxiRoute route)
    {
        output.WriteLine(string.Join(" ", route.Segments.Select(s => $"{s.FromNodeId}>{s.ToNodeId}({s.TaxiwayName})")));
        foreach (HoldShortPoint hold in route.HoldShortPoints)
        {
            output.WriteLine($"hold #{hold.NodeId} {hold.Reason} {hold.TargetName} exempt from {hold.ExemptFromNodeId}");
        }
    }

    private static List<GroundNode> Bars(AirportGroundLayout layout, string runway, string taxiway) =>
        [
            .. layout.Nodes.Values.Where(n =>
                (n.Type == GroundNodeType.RunwayHoldShort)
                && (n.RunwayId is { } id)
                && id.Contains(runway)
                && n.Edges.Any(e => e.MatchesTaxiway(taxiway))
            ),
        ];

    /// <summary>28R's bar on G on the side away from 28L, where the arrival leaves the runway.</summary>
    private static GroundNode NorthBarOnG(AirportGroundLayout layout) => Bars(layout, "28R", "G").MaxBy(n => n.Position.Lat)!;

    private static GroundNode OnRunwayAtG(AirportGroundLayout layout) =>
        layout
            .Nodes.Values.Where(n => n.Edges.Any(e => e.IsRunwayCenterline))
            .MinBy(n => GeoMath.DistanceNm(n.Position, NorthBarOnG(layout).Position))!;

    private static AirportGroundLayout LoadOak() =>
        GeoJsonParser.Parse(
            "oak",
            File.ReadAllText(Path.Combine("TestData", "oak.geojson")),
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: []),
            FilletMode.Standard
        );

    private static GroundViewModel ViewModel(AirportGroundLayout layout)
    {
        TestVnasData.EnsureInitialized();
        var vm = new GroundViewModel(new ServerConnection(), (_, _, _) => Task.CompletedTask, onSelectionChanged: null, preferences: null)
        {
            RoomActiveRunways = () => new Dictionary<string, IReadOnlyList<string>>(),
            SessionAutoCrossRunwayMode = () => AutoCrossRunwayMode.Off,
        };
        vm.SetDomainLayoutForTesting(layout);
        return vm;
    }
}
