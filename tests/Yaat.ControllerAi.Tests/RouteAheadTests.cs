using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;

namespace Yaat.ControllerAi.Tests;

/// <summary>Which bar an aircraft stops at next, and how far away it is.</summary>
public class RouteAheadTests
{
    private static readonly AircraftPicture Taxiing = Pictures.Taxiing("AAL1", 2500);

    [Theory]
    [InlineData(BarKind.RunwayCrossing, 500.0, null)]
    [InlineData(BarKind.DepartureRunway, null, 500.0)]
    [InlineData(BarKind.Taxiway, null, null)]
    public void FirstUnclearedBar_IsTheOneThatCounts(BarKind kind, double? crossingFt, double? departureFt)
    {
        AircraftPicture aircraft = Taxiing.WithBar(1, kind, isCleared: false);

        Assert.Equal(crossingFt, RouteAhead.NextCrossing(aircraft.Place, aircraft.Route)?.DistanceFt);
        Assert.Equal(departureFt, RouteAhead.DepartureBar(aircraft.Place, aircraft.Route)?.DistanceFt);
    }

    [Theory]
    [InlineData(BarKind.RunwayCrossing)]
    [InlineData(BarKind.DepartureRunway)]
    [InlineData(BarKind.Taxiway)]
    public void ClearedBar_IsPassedOver(BarKind kind)
    {
        AircraftPicture aircraft = Taxiing.WithBar(1, kind, isCleared: true);

        Assert.Null(RouteAhead.NextCrossing(aircraft.Place, aircraft.Route));
        BarAhead? ahead = RouteAhead.DepartureBar(aircraft.Place, aircraft.Route);
        Assert.Equal(new BarAhead(new HoldBar(30, BarKind.DepartureRunway, IsCleared: false), 2500), ahead);
    }

    [Fact]
    public void BarOnADrivenLeg_IsNeverRead()
    {
        AircraftPicture aircraft = Taxiing.WithBar(0, BarKind.RunwayCrossing, isCleared: false);

        Assert.Null(RouteAhead.NextCrossing(aircraft.Place, aircraft.Route));
        Assert.Equal(2500, RouteAhead.DepartureBar(aircraft.Place, aircraft.Route)?.DistanceFt);
    }

    [Fact]
    public void AircraftBeforeTheStartOfItsLeg_IsFartherThanTheLegIsLong()
    {
        AircraftPicture aircraft = Pictures.Taxiing("AAL1", 6300).WithRoute(route => route with { LegsDriven = 0 });

        Assert.Equal(6300, RouteAhead.DepartureBar(aircraft.Place, aircraft.Route)?.DistanceFt);
    }

    [Fact]
    public void RouteDriven_OrMissing_HasNothingAhead()
    {
        FieldRoute driven = Taxiing.Route! with { LegsDriven = 3, DrivenFt = 6000 };

        Assert.Null(RouteAhead.DepartureBar(Taxiing.Place, driven));
        Assert.Null(RouteAhead.DepartureBar(Taxiing.Place, null));
        Assert.Null(RouteAhead.NextCrossing(Taxiing.Place, null));
    }

    [Theory]
    [InlineData(BarKind.RunwayCrossing, false, 0.0)]
    [InlineData(BarKind.RunwayCrossing, true, null)]
    [InlineData(BarKind.DepartureRunway, false, null)]
    [InlineData(BarKind.Taxiway, false, null)]
    public void AircraftStoppedAtABar_IsAtItsCrossing_OnlyWhenThatIsUncleared(BarKind kind, bool isCleared, double? crossingFt)
    {
        var bar = new HoldBar(20, kind, isCleared);
        var stopped = new Place(PlaceKind.HoldingShort, bar);
        FieldRoute route = Taxiing.WithBar(1, kind, isCleared).Route!;

        BarAhead? ahead = RouteAhead.NextCrossing(stopped, route);

        Assert.Equal(crossingFt, ahead?.DistanceFt);
        Assert.Equal(crossingFt is null ? null : bar, ahead?.Bar);
        Assert.Equal(ahead, RouteAhead.NextCrossing(stopped, null));
        Assert.Null(RouteAhead.DepartureBar(stopped, route));
    }

    [Fact]
    public void AircraftThatIsNotTaxiing_HasNothingAhead()
    {
        FieldRoute route = Taxiing.WithBar(1, BarKind.RunwayCrossing, isCleared: false).Route!;
        foreach (PlaceKind kind in Enum.GetValues<PlaceKind>().Where(kind => kind != PlaceKind.Taxiing))
        {
            var place = new Place(kind, null);

            Assert.Null(RouteAhead.NextCrossing(place, route));
            Assert.Null(RouteAhead.DepartureBar(place, Taxiing.Route));
        }
    }
}
