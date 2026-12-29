using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.Sim.ControllerAi;
using Yaat.Sim.ControllerAi.Host;
using Yaat.Sim.ControllerAi.Rules;
using Yaat.Sim.Data.Airport;
using Yaat.Sim.Data.Vnas;
using Yaat.Sim.Simulation;

namespace Yaat.Sim.Tests.ControllerAi;

/// <summary>The rows of places, routes and fields Yaat.Sim fills in for the core, from the real taxi from OAK's SIG1 to runway 30.</summary>
public class RouteRowsTests
{
    private const string Other = "N9ZZ";

    private readonly ArtccConfigRoot? _zoa = TestArtccConfig.LoadZoa();

    public RouteRowsTests()
    {
        TestVnasData.EnsureInitialized();
    }

    [Fact]
    public void TaxiTo30WithCrossings_EveryTick_TheRowsGiveTheDistanceLeft()
    {
        if (_zoa is null)
        {
            return;
        }

        TaxiRouteProgressTests.TaxiRun run = TaxiRouteProgressTests.Taxiing(_zoa);
        IReadOnlyList<RouteLeg>? legs = null;
        var kinds = new HashSet<PlaceKind>();
        var cleared = new HashSet<int>();
        for (int t = 0; (t < 900) && !TaxiRouteProgressTests.IsAtTheDepartureBar(run.Aircraft); t++)
        {
            run.Engine.TickOneSecond();
            TaxiRouteProgressTests.CrossWhenStopped(run);
            Place place = RouteRows.PlaceOf(run.Aircraft);
            FieldRoute row = RouteRows.RouteOf(run.Aircraft, run.Layout)!;
            kinds.Add(place.Kind);
            cleared.UnionWith(row.Bars.Where(bar => bar.Bar.IsCleared).Select(bar => bar.Bar.Node));

            Assert.Equal(place.Kind == PlaceKind.HoldingShort, place.Bar is not null);
            legs ??= row.Legs;
            Assert.Same(legs, row.Legs);
            Assert.Equal(Math.Min(run.Route.CurrentSegmentIndex, run.Route.Segments.Count), row.LegsDriven);
            if (place.Kind == PlaceKind.Taxiing)
            {
                AssertFirstUnclearedBar(run.Aircraft, row);
            }
        }

        Assert.Equal(run.Route.Segments.Select(segment => segment.ToNodeId), legs?.Select(leg => leg.To));
        Assert.Superset(new HashSet<PlaceKind> { PlaceKind.Taxiing, PlaceKind.HoldingShort, PlaceKind.CrossingRunway }, kinds);
        Assert.Equal(2, cleared.Count);
    }

    [Fact]
    public void RouteGivenMoreSegments_GetsTheirLegsToo()
    {
        if (_zoa is null)
        {
            return;
        }

        TaxiRouteProgressTests.TaxiRun run = TaxiRouteProgressTests.MovingTaxi(_zoa);
        IReadOnlyList<RouteLeg> before = RouteRows.RouteOf(run.Aircraft, run.Layout)!.Legs;

        // What a CROSS at the route's last bar does: the way across is appended to the route.
        TaxiRouteSegment appended = run.Route.Segments[^1];
        run.Route.Segments.Add(appended);
        IReadOnlyList<RouteLeg> after = RouteRows.RouteOf(run.Aircraft, run.Layout)!.Legs;

        Assert.Equal(before, after.Take(before.Count));
        Assert.Equal(before.Count + 1, after.Count);
        Assert.Equal(before[^1].EndFt + (appended.Edge.DistanceNm * GeoMath.FeetPerNm), after[^1].EndFt, 1e-6);
    }

    [Fact]
    public void DrivenRoute_HasItsWholeLengthBehindIt()
    {
        if (_zoa is null)
        {
            return;
        }

        TaxiRouteProgressTests.TaxiRun run = TaxiRouteProgressTests.MovingTaxi(_zoa);
        run.Route.CurrentSegmentIndex = run.Route.Segments.Count;

        FieldRoute row = RouteRows.RouteOf(run.Aircraft, run.Layout)!;

        Assert.Equal(row.Legs.Count, row.LegsDriven);
        Assert.Equal(row.Legs[^1].EndFt, row.DrivenFt);
    }

    [Fact]
    public void Picture_SaysWhoWorksTheAircraft_AndGivesARouteOnlyOnTheGround()
    {
        if (_zoa is null)
        {
            return;
        }

        TaxiRouteProgressTests.TaxiRun run = TaxiRouteProgressTests.MovingTaxi(_zoa);
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AircraftState airborne = AiTestFixture.Airborne(Other, run.Aircraft.Position.Lat, run.Aircraft.Position.Lon, 3000);
        airborne.Ground.AssignedTaxiRoute = run.Route;

        TrafficPicture picture = Build(run.Engine, [run.Aircraft, airborne], ground);

        AircraftPicture taxiing = picture.Aircraft.Single(aircraft => aircraft.Id == AiTestFixture.Callsign);
        Assert.Equal(("OAK", ground.PositionId), (taxiing.FieldId, taxiing.ResponsiblePositionId));
        Assert.Equal(new Place(PlaceKind.Taxiing, null), taxiing.Place);
        Assert.NotNull(taxiing.Route);
        AircraftPicture above = picture.Aircraft.Single(aircraft => aircraft.Id == Other);
        Assert.Equal((null, null), (above.FieldId, above.ResponsiblePositionId));
        Assert.Equal(new Place(PlaceKind.Airborne, null), above.Place);
        Assert.Null(above.Route);
    }

    [Fact]
    public void Fields_AreThoseWithAircraftOnThem_WithTheirTowerWhileSomebodyWorksIt()
    {
        if (_zoa is null)
        {
            return;
        }

        SimulationEngine engine = AiTestFixture.Load(AiTestFixture.ParkedAtOak, _zoa, 7, []);
        AiPositionConfig ground = TestAiPositions.OakGround(_zoa);
        AiPositionConfig tower = TestAiPositions.OakTower(_zoa);
        // Half Moon Bay has no control tower, so the facility config lists no cab for it.
        AircraftState atHalfMoonBay = new()
        {
            Callsign = Other,
            AircraftType = "C172",
            Position = new LatLon(37.5134, -122.5011),
            IsOnGround = true,
            AirportId = "KHAF",
        };
        AircraftState[] aircraft = [engine.FindAircraft(AiTestFixture.Callsign)!, atHalfMoonBay];

        Assert.Equal([new FieldPicture("HAF", null), new FieldPicture("OAK", null)], Build(engine, aircraft, ground).Fields);
        Assert.Equal([new FieldPicture("HAF", null), new FieldPicture("OAK", "OAK_TWR")], Build(engine, aircraft, ground, tower).Fields);

        engine.Scenario!.ArtccConfig = null;
        Assert.All(Build(engine, aircraft, ground, tower).Fields, field => Assert.Null(field.TowerPosition));
    }

    /// <summary>The bar the rows give first, and its distance, against the sum over the route's own segments.</summary>
    private static void AssertFirstUnclearedBar(AircraftState aircraft, FieldRoute row)
    {
        RouteBar? first = row.Bars.FirstOrDefault(bar => (bar.Leg >= row.LegsDriven) && !bar.Bar.IsCleared);
        double? toCrossing = TaxiRouteProgressTests.SumToFirstBarFt(aircraft, HoldShortReason.RunwayCrossing);
        double? toDeparture = TaxiRouteProgressTests.SumToFirstBarFt(aircraft, HoldShortReason.DestinationRunway);
        Assert.Equal((toCrossing is null) ? BarKind.DepartureRunway : BarKind.RunwayCrossing, first?.Bar.Kind);
        TaxiRouteProgressTests.AssertSameFt(toCrossing ?? toDeparture, (first is null) ? null : row.Legs[first.Leg].EndFt - row.DrivenFt);
    }

    private static TrafficPicture Build(SimulationEngine engine, IReadOnlyList<AircraftState> aircraft, params AiPositionConfig[] staffed) =>
        PictureBuilder.Build(new RuleProbe(engine, staffed).Scope(aircraft, 1000), new DeparturePosition());
}
