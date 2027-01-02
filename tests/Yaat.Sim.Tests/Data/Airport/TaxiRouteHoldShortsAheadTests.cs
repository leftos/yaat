using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Airport.Precompute;
using Yaat.Sim.Data.Faa;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Phases.Tower;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.Data.Airport;

/// <summary>
/// <see cref="TaxiRoute.HoldShortsAhead"/> on real KOAK routes: a C172 on stand GA7 cleared over B's 28R bar to 28L.
/// </summary>
public class TaxiRouteHoldShortsAheadTests(ITestOutputHelper output)
{
    private const string Callsign = "N738SP";

    private AircraftState? Taxiing(string command, AutoCrossRunwayMode autoCross) => Engine(command, autoCross)?.FindAircraft(Callsign);

    private SimulationEngine? Engine(string command, AutoCrossRunwayMode autoCross)
    {
        TestVnasData.EnsureInitialized();
        var groundData = new TestAirportGroundData();
        if (groundData.GetLayout("OAK") is not { } layout)
        {
            output.WriteLine("SKIP: KOAK layout unavailable");
            return null;
        }

        GroundNode stand = GroundNodeLookup.Parking(layout, "GA7");
        var aircraft = new AircraftState
        {
            Callsign = Callsign,
            AircraftType = "C172",
            Position = stand.Position,
            TrueHeading = stand.TrueHeading ?? new TrueHeading(135),
            IsOnGround = true,
            FlightPlan = new AircraftFlightPlan { Departure = "OAK", Destination = "SAC" },
            Phases = new PhaseList(),
        };
        aircraft.Phases.Add(new HoldingInPositionPhase());
        aircraft.Phases.Start(CommandDispatcher.BuildMinimalContext(aircraft, ActiveRunways.Empty, layout));
        aircraft.Ground.Layout = layout;
        var engine = new SimulationEngine(groundData, PushPlanStore.CreateShipped());
        engine.World.AddAircraft(aircraft);
        engine.Scenario = new SimScenarioState
        {
            ScenarioId = "test-hold-shorts-ahead",
            ScenarioName = "Hold shorts ahead",
            RngSeed = 42,
            OriginalScenarioJson = "{}",
            PrimaryAirportId = "OAK",
            AutoCrossRunwayMode = autoCross,
        };
        Send(engine, command);
        return engine;
    }

    private void Send(SimulationEngine engine, string command)
    {
        CommandResult result = engine.SendCommand(Callsign, command);
        output.WriteLine($"{command}: {result.Message}");
        Assert.True(result.Success, result.Message);
    }

    /// <summary>Ticks until the aircraft's current phase is a <typeparamref name="T"/> that is <paramref name="it"/>.</summary>
    private static AircraftState TickUntil<T>(SimulationEngine engine, Func<T, bool> it)
        where T : Phase
    {
        for (int t = 0; t < 900; t++)
        {
            engine.TickOneSecond();
            if (engine.FindAircraft(Callsign) is { Phases.CurrentPhase: T phase } aircraft && it(phase))
            {
                return aircraft;
            }
        }

        throw new InvalidOperationException($"never reached {typeof(T).Name}");
    }

    private static (string? Target, string Reason, bool Cleared)[] Rows(AircraftState aircraft) =>
        [.. aircraft.ActiveOrStoredTaxiRoute!.HoldShortsAhead(aircraft).Select(row => (row.Target, row.Reason, row.Cleared))];

    [Theory]
    [InlineData("TAXI D C B RWY 28L", AutoCrossRunwayMode.Off, false)]
    [InlineData("TAXI D C B RWY 28L", AutoCrossRunwayMode.All, true)]
    [InlineData("TAXI D C B RWY 28L CROSS 28R", AutoCrossRunwayMode.Off, true)]
    public void ACrossingIsCleared_ByTheAutoCrossOrACrossInTheTaxi(string command, AutoCrossRunwayMode autoCross, bool cleared)
    {
        if (Taxiing(command, autoCross) is not { } aircraft)
        {
            return;
        }

        Assert.Equal([("28R/10L", "RunwayCrossing", cleared), ("28L", "DestinationRunway", false)], Rows(aircraft));
    }

    /// <summary>
    /// A taxiway's stop is where the nose stops, half the aircraft ahead of the stored stop of its centre and still short of the node;
    /// a runway's bar is the stop itself.
    /// </summary>
    [Fact]
    public void ATaxiwayHold_CarriesItsStopBesideTheNode()
    {
        if (Taxiing("TAXI D C B HS E RWY 28L", AutoCrossRunwayMode.Off) is not { } aircraft)
        {
            return;
        }

        IReadOnlyList<TaxiHoldShortDto> rows = aircraft.Ground.AssignedTaxiRoute!.HoldShortsAhead(aircraft);

        LatLon nose = Assert.NotNull(rows[0].HoldsAt);
        HoldShortPoint hold = aircraft.Ground.AssignedTaxiRoute!.HoldOfNode(rows[0].NodeId)!;
        LatLon node = aircraft.Ground.Layout!.Nodes[rows[0].NodeId].Position;
        var centre = new LatLon(hold.Latitude!.Value, hold.Longitude!.Value);
        double halfLengthFt = AircraftLength.ResolveFt(aircraft.AircraftType) / 2.0;
        double aheadFt = GeoMath.DistanceNm(centre, nose) * GeoMath.FeetPerNm;
        double noseToNodeFt = GeoMath.DistanceNm(nose, node) * GeoMath.FeetPerNm;
        double centreToNodeFt = GeoMath.DistanceNm(centre, node) * GeoMath.FeetPerNm;
        output.WriteLine($"nose {aheadFt:F1} ft ahead of the centre, {noseToNodeFt:F1} ft from the node; centre {centreToNodeFt:F1} ft");
        Assert.InRange(aheadFt, halfLengthFt - 0.5, halfLengthFt + 0.5);
        Assert.InRange(centreToNodeFt - noseToNodeFt, halfLengthFt - 1.0, halfLengthFt + 0.5);
        Assert.All(rows.Skip(1), row => Assert.Null(row.HoldsAt));
    }

    /// <summary>A route a TAXI on the rollout stores behind the exit is read before it starts.</summary>
    [Fact]
    public void AStoredRouteNotYetStarted_ListsItsBars()
    {
        if (Taxiing("TAXI D C B RWY 28L", AutoCrossRunwayMode.Off) is not { } aircraft)
        {
            return;
        }

        aircraft.Phases!.TaxiRoute = aircraft.Ground.AssignedTaxiRoute;
        aircraft.Ground.AssignedTaxiRoute = null;

        Assert.Equal([("28R/10L", "RunwayCrossing", false), ("28L", "DestinationRunway", false)], Rows(aircraft));
    }

    [Fact]
    public void ACompletedRoute_ListsNothing()
    {
        if (Taxiing("TAXI D C B RWY 28L", AutoCrossRunwayMode.Off) is not { } aircraft)
        {
            return;
        }

        TaxiRoute route = aircraft.Ground.AssignedTaxiRoute!;
        route.CurrentSegmentIndex = route.Segments.Count;

        Assert.Empty(route.HoldShortsAhead(aircraft));
    }

    /// <summary>
    /// The bar the aircraft holds at heads the list though the route index has moved past it, through its release, until the crossing
    /// begins. A new clearance that starts at that bar and holds there again lists it once.
    /// </summary>
    [Fact]
    public void HeldAtARunwayBar_ItHeadsTheList_UntilTheCrossingBegins()
    {
        if (Engine("TAXI D C B RWY 28L", AutoCrossRunwayMode.Off) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = TickUntil<HoldingShortPhase>(engine, _ => true);
        Assert.Equal([("28R/10L", "RunwayCrossing", false), ("28L", "DestinationRunway", false)], Rows(aircraft));

        Send(engine, "TAXI B RWY 28L HS 28R");
        aircraft = TickUntil<HoldingShortPhase>(engine, _ => true);
        Assert.Equal([("28R/10L", "ExplicitHoldShort", false), ("28L", "DestinationRunway", false)], Rows(aircraft));

        Send(engine, "CROSS 28R");
        Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal([("28R/10L", "ExplicitHoldShort", true), ("28L", "DestinationRunway", false)], Rows(aircraft));

        aircraft = TickUntil<CrossingRunwayPhase>(engine, _ => true);
        Assert.Equal([("28L", "DestinationRunway", false)], Rows(aircraft));
    }

    [Fact]
    public void HeldAtATaxiway_ItHeadsTheList_UntilTheTaxiResumes()
    {
        if (Engine("TAXI D C B HS E RWY 28L", AutoCrossRunwayMode.Off) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = TickUntil<HoldingShortPhase>(engine, _ => true);
        Assert.Equal([("E", "ExplicitHoldShort", false), ("28R/10L", "RunwayCrossing", false), ("28L", "DestinationRunway", false)], Rows(aircraft));
        Assert.NotNull(aircraft.Ground.AssignedTaxiRoute!.HoldShortsAhead(aircraft)[0].HoldsAt);

        Send(engine, "RES");
        aircraft = TickUntil<TaxiingPhase>(engine, _ => aircraft.Ground.CurrentTaxiway == "B");
        Assert.Equal([("28R/10L", "RunwayCrossing", false), ("28L", "DestinationRunway", false)], Rows(aircraft));
    }

    [Theory]
    [InlineData("LUAW 28L")]
    [InlineData("CTO 28L")]
    public void HeldAtTheDepartureBar_ItIsListed_ThroughItsRelease_UntilTheLineUpBegins(string release)
    {
        if (Engine("TAXI D C B RWY 28L CROSS 28R", AutoCrossRunwayMode.Off) is not { } engine)
        {
            return;
        }

        AircraftState aircraft = TickUntil<HoldingShortPhase>(engine, phase => phase.HoldShort.Reason == HoldShortReason.DestinationRunway);
        Assert.Equal([("28L", "DestinationRunway", false)], Rows(aircraft));

        Send(engine, release);
        Assert.IsType<HoldingShortPhase>(aircraft.Phases?.CurrentPhase);
        Assert.Equal([("28L", "DestinationRunway", true)], Rows(aircraft));

        aircraft = TickUntil<LineUpPhase>(engine, _ => true);
        Assert.Empty(Rows(aircraft));
    }
}
