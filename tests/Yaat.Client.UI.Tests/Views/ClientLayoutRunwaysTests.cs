using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Xunit;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.UI.Tests.Fakes;
using Yaat.Client.ViewModels;
using Yaat.Client.Views;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Testing;

namespace Yaat.Client.UI.Tests.Views;

/// <summary>
/// The layout the client rebuilds from the server's carries its runways, so what the client plans on it (a push's clearances, a
/// taxi route's bars) reads the same runways as the simulation does.
/// </summary>
public class ClientLayoutRunwaysTests
{
    [AvaloniaTheory]
    [InlineData("SFO")]
    [InlineData("OAK")]
    public void TheRebuiltLayout_HasTheServersRunways(string airport)
    {
        (AirportGroundLayout server, AirportGroundLayout client) = Layouts(airport);

        Assert.NotEmpty(server.Runways);
        Assert.Equal(server.Runways.Select(r => (r.Name, r.Id, r.WidthFt)), client.Runways.Select(r => (r.Name, r.Id, r.WidthFt)));
        Assert.Equal(server.Runways.SelectMany(r => r.EndDesignators), client.Runways.SelectMany(r => r.EndDesignators));
        Assert.All(server.Runways.Zip(client.Runways), pair => Assert.Equal(pair.First.Coordinates, pair.Second.Coordinates));
    }

    /// <summary>The widest runway caps every taxiway's design group, and with it the clearance a push keeps.</summary>
    [AvaloniaTheory]
    [InlineData("SFO")]
    [InlineData("OAK")]
    public void TheRebuiltLayout_GivesEachTaxiwayTheServersDesignGroup(string airport)
    {
        (AirportGroundLayout server, AirportGroundLayout client) = Layouts(airport);
        string[] taxiways =
        [
            .. server.Edges.Where(e => !e.IsRunwayCenterline && !e.IsRamp).Select(e => e.TaxiwayName).Distinct().Order(StringComparer.Ordinal),
        ];

        Assert.NotEmpty(taxiways);
        Assert.Equal(taxiways.Select(name => (name, GroupOf(server, name))), taxiways.Select(name => (name, GroupOf(client, name))));
    }

    /// <summary>
    /// TTN seats 16/34's bars 200 ft from the centreline, nearer than a runway that wide has them by its width alone: judged by
    /// the server's distance they are real bars, so the "Exit at" box offers the exits the simulation lists.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("16")]
    [InlineData("34")]
    public void RunwayExits_WhereBarsSitNearerThanTheWidthRule_AreListed(string end)
    {
        TestVnasData.EnsureInitialized();
        (AirportGroundLayout server, MainViewModel main) = Loaded("TTN", "TTN");
        GroundRunway runway = server.FindRunway(end) ?? throw new InvalidOperationException($"TTN has no runway {end}");
        Assert.Equal(200.0, runway.HoldShortStandoffFt);
        RunwayInfo landing = NavigationDatabase.Instance.GetRunway("TTN", end) ?? throw new InvalidOperationException($"no TTN {end} in the navdata");
        var arrival = new AircraftModel
        {
            Callsign = "UAL100",
            AircraftType = "B738",
            Destination = "KTTN",
            AssignedRunway = end,
        };
        main.Aircraft.Clear();
        main.Aircraft.Add(arrival);
        var host = new ClientMenuHost(main, arrival, new Border());

        foreach (ExitSide side in new[] { ExitSide.Left, ExitSide.Right })
        {
            List<string> expected = [.. LandingPhase.ListRunwayExits(server, landing, side).Select(exit => exit.Taxiway)];
            Assert.Equal(expected, host.GetRunwayExits("UAL100", side).Select(exit => exit.Taxiway));
        }

        Assert.NotEmpty(host.GetRunwayExits("UAL100", ExitSide.Left).Concat(host.GetRunwayExits("UAL100", ExitSide.Right)));
    }

    /// <summary>
    /// OAK's painted bars sit a little nearer than the holding distance of their runways (D at 15/33, B at 28R/10L), and the
    /// server takes them for hold lines all the same: the "Exit at" box offers the exits the simulation lists, these included.
    /// </summary>
    [AvaloniaTheory]
    [InlineData("15", "33", "D")]
    [InlineData("28R", "10L", "B")]
    public void RunwayExits_WhereBarsSitOnPaint_AreListed(string end, string otherEnd, string paintedTaxiway)
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout server = OaklandOnItsTowerCabMap();
        MainViewModel main = MainShowing(MenuGoldenFixtures.ToGroundLayoutDto(server));
        var listed = new List<string>();

        foreach (string landingEnd in new[] { end, otherEnd })
        {
            foreach (ExitSide side in new[] { ExitSide.Left, ExitSide.Right })
            {
                List<string> exits = ClientExits(main, landingEnd, side);
                Assert.Equal(SimulationExits(server, landingEnd, side), exits);
                listed.AddRange(exits);
            }
        }

        Assert.Contains(paintedTaxiway, listed);
    }

    /// <summary>A server that sends neither the bars' flags nor the runways' distances: no exit is dropped for its bar's distance.</summary>
    [AvaloniaTheory]
    [InlineData("15", "D")]
    [InlineData("33", "D")]
    public void RunwayExits_FromAnOlderServer_KeepEveryExitTheSimulationLists(string end, string paintedTaxiway)
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout server = OaklandOnItsTowerCabMap();
        var sent = MenuGoldenFixtures.ToGroundLayoutDto(server);
        MainViewModel main = MainShowing(
            sent with
            {
                Nodes = [.. sent.Nodes.Select(node => node with { IsShortBar = null })],
                Runways = [.. (sent.Runways ?? []).Select(runway => runway with { HoldShortStandoffFt = null })],
            }
        );

        string[] expected = [.. SimulationExits(server, end, ExitSide.Left), .. SimulationExits(server, end, ExitSide.Right)];
        string[] actual = [.. ClientExits(main, end, ExitSide.Left), .. ClientExits(main, end, ExitSide.Right)];

        Assert.Contains(paintedTaxiway, expected);
        Assert.Subset(actual.ToHashSet(), expected.ToHashSet());
    }

    private static List<string> SimulationExits(AirportGroundLayout server, string end, ExitSide side)
    {
        RunwayInfo landing = NavigationDatabase.Instance.GetRunway("OAK", end) ?? throw new InvalidOperationException($"no OAK {end} in the navdata");
        return [.. LandingPhase.ListRunwayExits(server, landing, side).Select(exit => exit.Taxiway)];
    }

    private static List<string> ClientExits(MainViewModel main, string end, ExitSide side)
    {
        var arrival = new AircraftModel
        {
            Callsign = "UAL100",
            AircraftType = "B738",
            Destination = "KOAK",
            AssignedRunway = end,
        };
        main.Aircraft.Clear();
        main.Aircraft.Add(arrival);
        return [.. new ClientMenuHost(main, arrival, new Border()).GetRunwayExits("UAL100", side).Select(exit => exit.Taxiway)];
    }

    /// <summary>OAK as the server builds it: on its tower-cab map, whose painted holding lines seat the bars.</summary>
    private static AirportGroundLayout OaklandOnItsTowerCabMap()
    {
        string testData = Path.Combine(AppContext.BaseDirectory, "TestData");
        return GeoJsonParser.Parse(
            "OAK",
            File.ReadAllText(Path.Combine(testData, "oak.geojson")),
            "OAK",
            new LayoutInputs(
                [],
                TowerCabVideoMap.Read(File.ReadAllText(Path.Combine(testData, "TowerCabMaps", "oak.geojson"))),
                SpotEdges: [],
                CornerFillets: CornerFilletOverrides.None,
                Helipads: []
            ),
            FilletMode.Standard
        );
    }

    private static MainViewModel MainShowing(GroundLayoutDto dto)
    {
        var main = new MainViewModel(new FakeFilePickerService());
        main.Ground.SetLayoutForTesting(dto);
        return main;
    }

    private static AirplaneDesignGroup GroupOf(AirportGroundLayout layout, string taxiway) =>
        AirplaneDesignGroups.ForTaxiway(layout, MovementAreaClassification.For(layout), taxiway);

    private static (AirportGroundLayout Server, AirportGroundLayout Client) Layouts(string airport)
    {
        (AirportGroundLayout server, MainViewModel main) = Loaded(airport, null);
        return (server, main.Ground.DomainLayout ?? throw new InvalidOperationException($"the client has no {airport} layout"));
    }

    /// <summary>The airport's layout, and a main view model whose ground view rebuilt it as the server sends it.</summary>
    /// <param name="airport">The airport, whose committed map is parsed.</param>
    /// <param name="runwayAirportCode">The code its runways are looked up under in the navdata, or null for the default width.</param>
    private static (AirportGroundLayout Server, MainViewModel Main) Loaded(string airport, string? runwayAirportCode)
    {
        string file = (airport == "TTN") ? "TTN.geojson" : $"{airport.ToLowerInvariant()}.geojson";
        AirportGroundLayout server = GeoJsonParser.Parse(
            airport,
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", file)),
            runwayAirportCode,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: []),
            FilletMode.Standard
        );
        return (server, MainShowing(MenuGoldenFixtures.ToGroundLayoutDto(server)));
    }
}
