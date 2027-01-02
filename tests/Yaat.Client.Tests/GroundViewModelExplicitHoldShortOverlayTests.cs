using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Yaat.Client.ContextMenus;
using Yaat.Client.Models;
using Yaat.Client.Services;
using Yaat.Client.Tests.TestHelpers;
using Yaat.Client.ViewModels;
using Yaat.Sim;
using Yaat.Sim.Commands;
using Yaat.Sim.Data;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using Yaat.Sim.Testing;

namespace Yaat.Client.Tests;

/// <summary>
/// A clearance's own hold shorts in the overlay's rebuilt route: the route text names none of a taxiway the route drives, so they
/// come from the bars the server lists (<see cref="AircraftModel.TaxiHoldShorts"/>). The overlay ends where the simulation's route does
/// (<see cref="AircraftModel.TaxiRouteEndNodeId"/>), also when a bar was added after the clearance or is already behind the aircraft.
/// </summary>
public class GroundViewModelExplicitHoldShortOverlayTests(ITestOutputHelper output)
{
    /// <summary>
    /// KCOS <c>TAXI A2 C2 HS A2</c> with A2/C2 declared a crossing of 17R/35L: a hold short not of the runway crossed makes it no bare
    /// crossing, so the route ends at C2's far bar. Without the hold short the overlay runs on until the tail is clear of the runway.
    /// </summary>
    [Fact]
    public void CosA2C2HsA2_OverlayEndsAtTheBarTheSimulationEndsAt()
    {
        using IDisposable _ = DeclaringA2C2();
        (GroundNode start, GroundNode join, AirportGroundLayout layout) = CosA2();

        (TaxiRoute flown, TaxiRoute drawn) = Taxi(layout, start, join, "A2", "TAXI A2 C2 HS A2");

        GroundNode end = flown.Segments[^1].Edge.ToNode;
        Assert.Equal(GroundNodeType.RunwayHoldShort, end.Type);
        Assert.Contains(end.Edges, e => e.MatchesTaxiway("C2"));
        Assert.Equal(end.Id, drawn.Segments[^1].ToNodeId);
    }

    /// <summary>
    /// KOAK <c>TAXI C D J HS C@J</c> from E short of C: the route starts at one crossing of C and holds at the other, on J. The server
    /// lists the bar's node, so the overlay holds there and not at the first crossing it meets.
    /// </summary>
    [Fact]
    public void OakCdjHsCAtJ_OverlayRunsOnToTheCrossingOnJ()
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout layout = Layout("OAK");
        GroundNode junction = Assert.IsType<GroundNode>(layout.FindIntersectionNode("E", "C"));
        GroundNode start = junction.Edges.First(e => e.MatchesTaxiway("E") && !e.MatchesTaxiway("C")).OtherNode(junction);

        (TaxiRoute flown, TaxiRoute drawn) = Taxi(layout, start, junction, "E", "TAXI C D J HS C@J");

        Assert.Contains(flown.Segments[^1].Edge.ToNode.Edges, e => e.MatchesTaxiway("J"));
        Assert.Equal(flown.Segments[^1].ToNodeId, drawn.Segments[^1].ToNodeId);
    }

    /// <summary>
    /// KOAK <c>TAXI D</c> from stand GA7, then <c>HS J</c> as its own command: the hold short adds a bar to the route and leaves its
    /// end where it was, so the overlay runs on past it and the ladder still offers the stops beyond, released or not.
    /// </summary>
    [Fact]
    public void OakDThenHsJ_OverlayKeepsTheRoutesEnd_AndTheLadderItsStopsPastTheBar()
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout layout = Layout("OAK");
        GroundNode stand = Assert.IsType<GroundNode>(layout.FindParkingByName("GA7"));
        (SimulationEngine engine, AircraftState aircraft) = Stopped(layout, stand, stand.TrueHeading ?? new TrueHeading(135), null);
        Send(engine, aircraft, "TAXI D");
        string[] stopsPastJ = StopsPast(Menu(aircraft), "J");
        Assert.NotEmpty(stopsPastJ);

        Send(engine, aircraft, "HS J");
        string[] stopsPastTheBar = StopsPast(Menu(aircraft), "J");
        AssertDrawnToTheEnd(aircraft);
        Assert.Equal(stopsPastJ, stopsPastTheBar);

        Send(engine, aircraft, "RES");
        AssertDrawnToTheEnd(aircraft);
        Assert.Equal(stopsPastJ, StopsPast(Menu(aircraft), "J"));
    }

    /// <summary>
    /// KOAK, 28R assigned and then a TAXI that names no runway, which keeps it: the overlay ends where the route does, not at a bar of 28R.
    /// </summary>
    [Theory]
    [InlineData("TAXI D C HS E")]
    [InlineData("TAXI D J HS 28R")]
    [InlineData("TAXIAUTO @29")]
    public void OakRunwayAssignedBeforeTheTaxi_OverlayEndsWhereTheRouteDoes(string taxi)
    {
        TestVnasData.EnsureInitialized();
        AirportGroundLayout layout = Layout("OAK");
        GroundNode stand = Assert.IsType<GroundNode>(layout.FindParkingByName("GA7"));
        (SimulationEngine engine, AircraftState aircraft) = Stopped(layout, stand, stand.TrueHeading ?? new TrueHeading(135), null);
        Send(engine, aircraft, "RWY 28R");

        Send(engine, aircraft, taxi);

        Assert.Equal("28R", aircraft.Phases?.AssignedRunway?.Designator);
        AssertDrawnToTheEnd(aircraft);
    }

    /// <summary>
    /// The KCOS clearance once the aircraft is past its hold short of A2 and holds at A2's 17R/35L bar: the server lists that hold
    /// short no more, and the overlay still ends at C2's far bar.
    /// </summary>
    [Fact]
    public void CosA2C2HsA2_PastTheHoldShort_OverlayStillEndsWhereTheSimulationDoes()
    {
        using IDisposable _ = DeclaringA2C2();
        (GroundNode start, GroundNode join, AirportGroundLayout layout) = CosA2();
        (SimulationEngine engine, AircraftState aircraft) = Stopped(
            layout,
            start,
            new TrueHeading(GeoMath.BearingTo(start.Position, join.Position)),
            "A2"
        );
        Send(engine, aircraft, "TAXI A2 C2 HS A2");
        TickUntilHolding(engine, aircraft, "A2");
        Send(engine, aircraft, "RES");
        TickUntilHolding(engine, aircraft, "35L");

        Assert.DoesNotContain(
            aircraft.Ground.AssignedTaxiRoute!.HoldShortsAhead(aircraft),
            bar => bar.Reason == nameof(HoldShortReason.ExplicitHoldShort)
        );
        AssertDrawnToTheEnd(aircraft);
    }

    /// <summary>The real navdata with A2/C2 at KCOS declared a crossing of 17R/35L.</summary>
    private static IDisposable DeclaringA2C2()
    {
        TestVnasData.EnsureInitialized();
        NavigationDatabase navDb = Assert.IsType<NavigationDatabase>(TestVnasData.NavigationDb);
        return NavigationDatabase.ScopedOverride(
            navDb.WithAirportSidecars(
                new AirportSidecarCatalog([
                    new AirportSidecar("KCOS") { CrossingPairs = [new CrossingPair("A2", "C2", "17R/35L", "declared by the test")] },
                ])
            )
        );
    }

    /// <summary>A2's end away from 17R/35L, and its join with that runway.</summary>
    private static (GroundNode Start, GroundNode Join, AirportGroundLayout Layout) CosA2()
    {
        AirportGroundLayout layout = Layout("COS");
        List<GroundNode> onA2 = layout.GetNodesOnTaxiway("A2");
        GroundNode join = Assert.Single(onA2, n => n.Edges.Any(e => e is GroundEdge { IsRunwayCenterline: true }));
        return (onA2.MaxBy(n => GeoMath.DistanceNm(n.Position, join.Position))!, join, layout);
    }

    private static void TickUntilHolding(SimulationEngine engine, AircraftState aircraft, string target)
    {
        for (int t = 0; t < 900; t++)
        {
            engine.TickOneSecond();
            if (aircraft.Phases?.CurrentPhase is HoldingShortPhase { HoldShort.TargetName: { } held } && held.Contains(target))
            {
                return;
            }
        }

        Assert.Fail($"never held short of {target}");
    }

    private void AssertDrawnToTheEnd(AircraftState aircraft)
    {
        TaxiRoute flown = aircraft.Ground.AssignedTaxiRoute!;
        Assert.Equal(flown.Segments[^1].ToNodeId, Draw(aircraft).Segments[^1].ToNodeId);
    }

    private HoldShortMenu Menu(AircraftState aircraft)
    {
        HoldShortMenu menu = ViewModel(aircraft.Ground.Layout!).GetHoldShortMenu(Sent(aircraft));
        output.WriteLine($"ladder: {string.Join(", ", menu.Rows.Select(row => $"{row.Command} {row.Label.DistanceFt:F0} ft"))}");
        return menu;
    }

    /// <summary>The ladder's commands beyond its stop at <paramref name="taxiway"/>.</summary>
    private static string[] StopsPast(HoldShortMenu menu, string taxiway) =>
        [.. menu.Rows.SkipWhile(row => row.Label.Name != taxiway).Skip(1).Select(row => row.Command)];

    private static AirportGroundLayout Layout(string airport) =>
        GeoJsonParser.Parse(
            airport,
            File.ReadAllText(Path.Combine("TestData", $"{airport.ToLowerInvariant()}.geojson")),
            null,
            new LayoutInputs([], VideoMap: null, SpotEdges: [], CornerFillets: CornerFilletOverrides.None, Helipads: []),
            FilletMode.Standard
        );

    /// <summary>
    /// The route the simulation gives a C172 stopped at <paramref name="start"/> facing <paramref name="facing"/> for
    /// <paramref name="command"/>, and the one the overlay rebuilds from what the server sends of it.
    /// </summary>
    private (TaxiRoute Flown, TaxiRoute Drawn) Taxi(
        AirportGroundLayout layout,
        GroundNode start,
        GroundNode facing,
        string currentTaxiway,
        string command
    )
    {
        (SimulationEngine engine, AircraftState aircraft) = Stopped(
            layout,
            start,
            new TrueHeading(GeoMath.BearingTo(start.Position, facing.Position)),
            currentTaxiway
        );
        Send(engine, aircraft, command);
        return (Assert.IsType<TaxiRoute>(aircraft.Ground.AssignedTaxiRoute), Draw(aircraft));
    }

    private static (SimulationEngine Engine, AircraftState Aircraft) Stopped(
        AirportGroundLayout layout,
        GroundNode at,
        TrueHeading heading,
        string? currentTaxiway
    )
    {
        var aircraft = new AircraftState
        {
            Callsign = "N950HS",
            AircraftType = "C172",
            Position = at.Position,
            TrueHeading = heading,
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = layout.AirportId },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new HoldingInPositionPhase());
        aircraft.Phases.Start(
            new PhaseContext
            {
                ActiveRunways = ActiveRunways.Empty,
                Aircraft = aircraft,
                Targets = aircraft.Targets,
                Category = AircraftCategorization.Categorize(aircraft.AircraftType),
                DeltaSeconds = 0,
                GroundLayout = layout,
                Logger = NullLogger.Instance,
            }
        );
        aircraft.Ground.Layout = layout;
        aircraft.Ground.CurrentTaxiway = currentTaxiway;
        var engine = new SimulationEngine(new SingleLayoutGroundData(layout), PushPlanStore.CreateShipped());
        engine.World.AddAircraft(aircraft);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "test-explicit-hold-short-overlay",
            ScenarioName = "Explicit hold short overlay",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = layout.AirportId,
            AutoCrossRunwayMode = AutoCrossRunwayMode.Off,
        };
        return (engine, aircraft);
    }

    private void Send(SimulationEngine engine, AircraftState aircraft, string command)
    {
        CommandResult result = engine.SendCommand(aircraft.Callsign, command);
        output.WriteLine($"{command}: {result.Message}");
        Assert.True(result.Success, $"{command} refused: {result.Message}");
    }

    private TaxiRoute Draw(AircraftState aircraft)
    {
        TaxiRoute flown = aircraft.Ground.AssignedTaxiRoute!;
        AircraftModel sent = Sent(aircraft);
        output.WriteLine($"on '{sent.CurrentTaxiway}', {sent.CurrentPhase}, runway '{sent.AssignedRunway}', text '{sent.TaxiRoute}'");
        output.WriteLine($"bars {string.Join(", ", sent.TaxiHoldShorts!)}");
        TaxiRoute drawn = Assert.IsType<TaxiRoute>(ViewModel(aircraft.Ground.Layout!).ResolveRemainingRoute(sent));
        output.WriteLine($"flown ends at #{flown.Segments[^1].ToNodeId}, drawn at #{drawn.Segments[^1].ToNodeId}");
        return drawn;
    }

    private static GroundViewModel ViewModel(AirportGroundLayout layout)
    {
        var vm = new GroundViewModel(
            new ServerConnection(),
            sendCommand: (_, _, _) => Task.CompletedTask,
            onSelectionChanged: null,
            preferences: null
        )
        {
            RoomActiveRunways = () => new Dictionary<string, IReadOnlyList<string>>(),
            SessionAutoCrossRunwayMode = () => AutoCrossRunwayMode.Off,
        };
        vm.SetDomainLayoutForTesting(layout);
        return vm;
    }

    /// <summary>The model of <paramref name="aircraft"/> as the server's fields make it.</summary>
    private static AircraftModel Sent(AircraftState aircraft)
    {
        TaxiRoute flown = aircraft.Ground.AssignedTaxiRoute!;
        return new AircraftModel
        {
            Callsign = aircraft.Callsign,
            AircraftType = aircraft.AircraftType,
            Position = aircraft.Position,
            Heading = aircraft.TrueHeading,
            CurrentTaxiway = aircraft.Ground.CurrentTaxiway ?? "",
            CurrentPhase = aircraft.Phases?.CurrentPhase?.Name ?? "",
            AssignedRunway = aircraft.Phases?.AssignedRunway?.Designator ?? "",
            TaxiRoute = flown.FormatTaxiwaySequence(),
            TaxiDestination = (flown.DestinationParking is { } stand) ? $"@{stand}" : "",
            TaxiHoldShorts = flown.HoldShortsAhead(aircraft),
            TaxiRouteEndNodeId = flown.EndNodeId,
            HasActiveTaxiRoute = true,
            IsOnGround = true,
        };
    }
}
