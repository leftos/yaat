using Xunit;
using Yaat.Sim.Commands;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Brains;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Knowledge;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Phases;
using Yaat.Sim.Phases.Ground;
using Yaat.Sim.Simulation;
using static Yaat.Sim.Tests.ControllerAi.GroundRuleHarness;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>
/// San Francisco's one-way taxi flow while 28R is in use, by the first route AI Ground chooses: A clockwise to 1R, B west from E toward
/// spot 11 and south from E toward M1.
/// </summary>
public class SfoTaxiFlowTests
{
    private const string Asker = "SWA200";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public SfoTaxiFlowTests()
    {
        TestVnasData.EnsureInitialized();
    }

    /// <summary>
    /// An arrival past 28L's bar rides B and turns onto A at the connector before its stand; off T or D it reaches B by A and F. No
    /// route drives A against the line to 1R.
    /// </summary>
    [Theory]
    [InlineData("E", "B17", "B H Y")]
    [InlineData("E", "B12", "B H Y")]
    [InlineData("E", "D16", "B T A T6B")]
    [InlineData("E", "F7", "B K A T7A")]
    [InlineData("E", "F15", "B Q1")]
    [InlineData("D", "B12", "D A F B H Y")]
    [InlineData("T", "B14", "T A F B H")]
    public void Arrival_RidesBToTheConnectorBeforeItsStand(string exit, string stand, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        (AiRuleScope scope, AircraftState arrival) = ArrivalOff(exit, null);
        Assert.Contains("28R", ArrivalRunways(scope));

        TaxiRoute first = FirstChoiceOf(scope, arrival, TaxiDestination.ToParking(stand));

        Assert.Equal(expected, Words(first));
        Assert.DoesNotContain(StretchesDriven(scope, arrival, first), stretch => (stretch.Taxiway == "A") && !stretch.ArrivalsOnly);
    }

    /// <summary>A departure to the 01s, or from spot 2 to 28L, already goes with the flow.</summary>
    [Theory]
    [InlineData("9", "1R", "T9 A A1")]
    [InlineData("7A", "1R", "T7A A A1")]
    [InlineData("6B", "1R", "T6B A A1")]
    [InlineData("2", "1L", "M2 A A1 A2")]
    [InlineData("2", "1R", "M2 A L L2")]
    [InlineData("2", "28L", "M2 A L LF F")]
    public void DepartureFromASpot_KeepsTheRoutersRoute(string spot, string runway, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        (AiRuleScope scope, AircraftState departure) = AtSpot(spot, null);
        Assert.Contains("28R", ArrivalRunways(scope));

        Assert.Equal(expected, Words(FirstChoiceOf(scope, departure, TaxiDestination.ToRunway(runway))));
    }

    /// <summary>A departure to the 28s from the 5 alley or Yankee drives A against the flow to F, not round by L.</summary>
    [Theory]
    [InlineData("C5", "28L", "T5B A AF F")]
    [InlineData("C5", "28R", "T5B A AF F C")]
    [InlineData("C11", "28L", "A AF F")]
    [InlineData("C11", "28R", "A AF F C")]
    [InlineData("D3", "28L", "T5A A AF F")]
    [InlineData("D3", "28R", "T5A A AF F C")]
    [InlineData("B12", "28L", "Y AY1 A AF F")]
    [InlineData("B12", "28R", "Y AY1 A AF F C")]
    [InlineData("B14", "28L", "H A AF F")]
    [InlineData("B14", "28R", "H A AF F C")]
    public void DepartureToThe28s_StillReachesFOverA(string stand, string runway, string expected)
    {
        if (_zoa is null)
        {
            return;
        }

        (AiRuleScope scope, AircraftState departure) = ParkedAt(stand, null);
        Assert.Contains("28R", ArrivalRunways(scope));

        Assert.Equal(expected, Words(FirstChoiceOf(scope, departure, TaxiDestination.ToRunway(runway))));
    }

    /// <summary>
    /// No gate's way to the 28s moves for the flow: the first choice has the taxiways and the length of the router's own route. Only where
    /// that route drives B west of E against the flow may it move, to one that is no longer and drives no stretch against the flow.
    /// </summary>
    [Theory]
    [InlineData("28L")]
    [InlineData("28R")]
    public void DepartureToThe28s_FromEveryGate_KeepsTheRoutersRoute_UnlessItDrivesBAgainstTheFlow(string runway)
    {
        if (_zoa is null)
        {
            return;
        }

        int kept = 0;
        int freed = 0;
        List<string> wrong = [];
        foreach (string gate in Gates())
        {
            if (RoutesFrom(gate, runway) is not { } routes)
            {
                continue;
            }

            double longerFt = routes.First.TotalDistanceFt - routes.Routers.TotalDistanceFt;
            bool mayMove = routes.RoutersAgainst.Exists(IsBWestOfE);
            bool right = mayMove
                ? (routes.FirstAgainst.Count == 0) && (longerFt <= 1.0)
                : (Words(routes.Routers) == Words(routes.First)) && (Math.Abs(longerFt) <= 1.0);
            kept += mayMove ? 0 : 1;
            freed += mayMove ? 1 : 0;
            if (!right)
            {
                wrong.Add(
                    $"{gate}: {Told(routes.Routers)} against [{Told(routes.RoutersAgainst)}] "
                        + $"became {Told(routes.First)} against [{Told(routes.FirstAgainst)}]"
                );
            }
        }

        Assert.NotEqual(0, kept);
        Assert.NotEqual(0, freed);
        Assert.True(wrong.Count == 0, $"{wrong.Count} of {kept + freed} gates to {runway} are wrong:\n{string.Join('\n', wrong)}");
    }

    /// <summary>With 19L in use the router's route is kept, though it drives stretches that bind it while 28R is in use.</summary>
    [Theory]
    [InlineData("E", "B17")]
    [InlineData("E", "D16")]
    [InlineData("D", "B12")]
    public void With19LInUse_NothingBinds(string exit, string stand)
    {
        if (_zoa is null)
        {
            return;
        }

        (AiRuleScope scope, AircraftState arrival) = ArrivalOff(exit, "19L");
        Assert.Equal(["19L"], ArrivalRunways(scope));
        AirportGroundLayout layout = scope.Tick.LayoutFor(arrival)!;
        TaxiRoute routers = TaxiInstruction.PreviewAuto(scope, arrival, layout, TaxiDestination.ToParking(stand))!;
        Assert.NotEmpty(StretchesDriven(scope, arrival, routers));

        Assert.Same(routers, TaxiFlow.FirstChoice(scope, arrival, layout, routers));
    }

    /// <summary>The names of the stands at the gates of the terminals, A1T to G105: a concourse's letter and a number.</summary>
    private static List<string> Gates() =>
        [
            .. new TestAirportGroundData()
                .GetLayout("SFO")!
                .Nodes.Values.Where(node => (node.Type == GroundNodeType.Parking) && (node.Name is [>= 'A' and <= 'G', >= '0' and <= '9', ..]))
                .Select(node => node.Name!)
                .Distinct()
                .Order(StringComparer.Ordinal),
        ];

    /// <summary>
    /// The router's own route from <paramref name="gate"/> and the first choice, each with the stretches that bind a departure it drives
    /// against the flow; null without a route.
    /// </summary>
    private DepartureRoutes? RoutesFrom(string gate, string runway)
    {
        (AiRuleScope scope, AircraftState departure) = ParkedAt(gate, null);
        AirportGroundLayout layout = scope.Tick.LayoutFor(departure)!;
        if (TaxiInstruction.PreviewAuto(scope, departure, layout, TaxiDestination.ToRunway(runway)) is not { } routers)
        {
            return null;
        }

        TaxiRoute first = TaxiFlow.FirstChoice(scope, departure, layout, routers)!;
        return new DepartureRoutes(routers, Against(routers), first, Against(first));

        List<AgainstFlowStretch> Against(TaxiRoute route) => [.. StretchesDriven(scope, departure, route).Where(stretch => !stretch.ArrivalsOnly)];
    }

    private sealed record DepartureRoutes(
        TaxiRoute Routers,
        List<AgainstFlowStretch> RoutersAgainst,
        TaxiRoute First,
        List<AgainstFlowStretch> FirstAgainst
    );

    /// <summary>Whether the stretch is a piece of B from B4 to E; the pieces from M1 to E are the south side's.</summary>
    private static bool IsBWestOfE(AgainstFlowStretch stretch) =>
        (stretch.Taxiway == "B") && (stretch.From is "B4" or "B3" or "B2" or "B1" or "Q" or "Q1" or "K" or "D" or "T");

    private static string Told(List<AgainstFlowStretch> stretches) =>
        string.Join(", ", stretches.Select(stretch => $"{stretch.Taxiway} {stretch.From}-{stretch.To}"));

    private static string Told(TaxiRoute route) => $"{Words(route)} ({route.TotalDistanceFt:F0} ft)";

    private static string Words(TaxiRoute route) => string.Join(' ', TaxiRouteFormatter.CleanTaxiwaySequence(route));

    private static IReadOnlyList<string> ArrivalRunways(AiRuleScope scope) =>
        scope.Tick.RunwayInUse.For("SFO", scope.Tick, scope.Position.PositionId)!.ArrivalRunways;

    private static List<AgainstFlowStretch> StretchesDriven(AiRuleScope scope, AircraftState aircraft, TaxiRoute route) =>
        [
            .. TaxiFlow
                .StretchesOf(scope.Tick.LayoutFor(aircraft)!)
                .Where(stretch => route.Segments.Exists(segment => stretch.Costed.Moves.Contains((segment.FromNodeId, segment.ToNodeId))))
                .Select(stretch => stretch.Known),
        ];

    /// <summary>A B738 60 ft past 28L's bar on <paramref name="exit"/>, facing B: where an arrival clear of the runway stops.</summary>
    private (AiRuleScope Scope, AircraftState Arrival) ArrivalOff(string exit, string? runwayInUse)
    {
        (SimulationEngine engine, AirportGroundLayout layout, AiPositionConfig ground) = Stage(runwayInUse);
        LatLon onB = GroundNodeOf(layout.FindIntersectionNode("B", exit), $"B/{exit} intersection").Position;
        GroundNode? bar = layout
            .GetRunwayHoldShortNodes("28L")
            .Where(node => node.Edges.Any(edge => edge.MatchesTaxiway(exit)))
            .MinBy(node => GeoMath.DistanceNm(node.Position, onB));
        LatLon atBar = GroundNodeOf(bar, $"runway 28L bar on {exit}").Position;
        LatLon past = GeoMath.ProjectPoint(atBar, new TrueHeading(GeoMath.BearingTo(atBar, onB)), 60.0 / GeoMath.FeetPerNm);
        return Asking(engine, ground, HoldingAtSfo(engine, layout, past, onB));
    }

    private (AiRuleScope Scope, AircraftState Departure) AtSpot(string spot, string? runwayInUse)
    {
        (SimulationEngine engine, AirportGroundLayout layout, AiPositionConfig ground) = Stage(runwayInUse);
        LatLon at = GroundNodeOf(layout.FindSpotNodeByName(spot), $"spot {spot}").Position;
        LatLon onA = GroundNodeOf(layout.FindNearestNodeOnTaxiway(at, "A", 2000), $"A near spot {spot}").Position;
        return Asking(engine, ground, HoldingAtSfo(engine, layout, at, onA));
    }

    private (AiRuleScope Scope, AircraftState Departure) ParkedAt(string stand, string? runwayInUse)
    {
        (SimulationEngine engine, AirportGroundLayout layout, AiPositionConfig ground) = Stage(runwayInUse);
        GroundNode at = GroundNodeOf(layout.FindParkingByName(stand), $"stand {stand}");
        AircraftState parked = HoldingAtSfo(engine, layout, at.Position, GeoMath.ProjectPoint(at.Position, at.TrueHeading!.Value, 0.05));
        parked.Phases = new PhaseList();
        parked.Phases.Add(new AtParkingPhase());
        parked.Phases.Start(CommandDispatcher.BuildMinimalContext(parked, ActiveRunways.Empty, layout));
        parked.Ground.ParkingSpot = stand;
        return Asking(engine, ground, parked);
    }

    /// <summary>
    /// SFO Ground with San Francisco the primary airport; a null <paramref name="runwayInUse"/> leaves the runways to the wind, which
    /// gives landing 28 and departing 01.
    /// </summary>
    private (SimulationEngine Engine, AirportGroundLayout Layout, AiPositionConfig Ground) Stage(string? runwayInUse)
    {
        AiPositionConfig ground = TestAiPositions.SfoGround(_zoa!);
        SimulationEngine engine = AiTestFixture.LoadWith(AiTestFixture.ParkedAtOak, _zoa!, 7, [ground], runwayInUse, p => new ObserverBrain(p));
        engine.Scenario!.PrimaryAirportId = "SFO";
        engine.World.Weather = new WeatherProfile { WindLayers = [new WindLayer { Direction = 300, Speed = 12 }] };
        AirportGroundLayout layout = new TestAirportGroundData().GetLayout("SFO") ?? throw new InvalidOperationException("SFO layout missing");
        return (engine, layout, ground);
    }

    private static AircraftState HoldingAtSfo(SimulationEngine engine, AirportGroundLayout layout, LatLon at, LatLon toward)
    {
        AircraftState aircraft = HoldingOnTheTaxiway(engine, layout, Asker, at, toward);
        aircraft.AirportId = "SFO";
        return aircraft;
    }

    private static (AiRuleScope Scope, AircraftState Aircraft) Asking(SimulationEngine engine, AiPositionConfig ground, AircraftState aircraft) =>
        (new RuleProbe(engine, ground).Scope([aircraft], engine.Scenario!.ElapsedSeconds), aircraft);
}
