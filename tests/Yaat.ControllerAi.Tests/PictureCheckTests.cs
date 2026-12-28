using Xunit;
using Yaat.ControllerAi.Picture;

namespace Yaat.ControllerAi.Tests;

/// <summary>What the core refuses in a picture's fields and routes.</summary>
public class PictureCheckTests
{
    private static readonly AircraftPicture Taxiing = Pictures.Taxiing("AAL1", 2500);

    [Fact]
    public void SoundRoute_Passes()
    {
        Check(Taxiing.WithBar(0, BarKind.RunwayCrossing, isCleared: true));
        Check(Taxiing.WithRoute(route => route with { LegsDriven = 0, DrivenFt = -300 }));
        Check(Taxiing.WithRoute(route => route with { LegsDriven = 3, DrivenFt = 6000 }));
        Check(Taxiing.WithRoute(route => route with { Legs = [new RouteLeg(10, 0), new RouteLeg(20, 0), new RouteLeg(30, 0)] }));
    }

    [Theory]
    [InlineData("a leg that ends before the one ahead of it")]
    [InlineData("a leg that ends before the start")]
    [InlineData("a leg of unknown length")]
    [InlineData("an endless leg")]
    [InlineData("driven an unknown way")]
    [InlineData("driven an endless way")]
    [InlineData("fewer than no legs driven")]
    [InlineData("more legs driven than there are")]
    [InlineData("bars out of order")]
    [InlineData("two bars on one leg")]
    [InlineData("a bar past the last leg")]
    [InlineData("a bar before the first leg")]
    [InlineData("a bar at another place than its leg's end")]
    public void UnsoundRoute_Throws(string why)
    {
        var crossing = new HoldBar(20, BarKind.RunwayCrossing, IsCleared: false);
        var departure = new HoldBar(30, BarKind.DepartureRunway, IsCleared: false);
        AircraftPicture aircraft = Taxiing.WithRoute(route =>
            why switch
            {
                "a leg that ends before the one ahead of it" => route with { Legs = WithSecondLegTo(route, 1999) },
                "a leg that ends before the start" => route with { Legs = [new RouteLeg(10, -1), .. route.Legs.Skip(1)] },
                "a leg of unknown length" => route with { Legs = WithSecondLegTo(route, double.NaN) },
                "an endless leg" => route with { Legs = [.. route.Legs.Take(2), new RouteLeg(30, double.PositiveInfinity)] },
                "driven an unknown way" => route with { DrivenFt = double.NaN },
                "driven an endless way" => route with { DrivenFt = double.NegativeInfinity },
                "fewer than no legs driven" => route with { LegsDriven = -1 },
                "more legs driven than there are" => route with { LegsDriven = 4 },
                "bars out of order" => route with { Bars = [new RouteBar(2, departure), new RouteBar(1, crossing)] },
                "two bars on one leg" => route with { Bars = [new RouteBar(2, departure), new RouteBar(2, departure)] },
                "a bar past the last leg" => route with { Bars = [new RouteBar(3, departure)] },
                "a bar before the first leg" => route with { Bars = [new RouteBar(-1, departure)] },
                "a bar at another place than its leg's end" => route with { Bars = [new RouteBar(1, departure)] },
                _ => throw new ArgumentOutOfRangeException(nameof(why), why, "Not a case of this test"),
            }
        );

        Assert.Throws<ArgumentException>(() => Check(aircraft));
    }

    [Theory]
    [InlineData("SFO", "OAK")]
    [InlineData("OAK", "OAK")]
    public void UnsortedOrRepeatedFields_Throws(string first, string second)
    {
        TrafficPicture picture = Pictures.Traffic(600, [], []) with { Fields = [new FieldPicture(first, null), new FieldPicture(second, null)] };

        Assert.Throws<ArgumentException>(() => PictureCheck.Check(picture));
    }

    [Fact]
    public void UnknownField_Throws() => Assert.Throws<ArgumentException>(() => Check(Taxiing with { FieldId = "SFO" }));

    [Fact]
    public void BarOnATaxiingAircraft_Throws()
    {
        var held = new Place(PlaceKind.Taxiing, new HoldBar(30, BarKind.DepartureRunway, IsCleared: false));

        Assert.Throws<ArgumentException>(() => Check(Taxiing with { Place = held }));
    }

    [Fact]
    public void HoldShortWithNoBar_Throws() =>
        Assert.Throws<ArgumentException>(() => Check(Taxiing with { Place = new Place(PlaceKind.HoldingShort, null) }));

    private static List<RouteLeg> WithSecondLegTo(FieldRoute route, double endFt) => [route.Legs[0], new RouteLeg(20, endFt), route.Legs[2]];

    private static void Check(AircraftPicture aircraft) =>
        PictureCheck.Check(Pictures.Traffic(600, [], [aircraft]) with { Fields = [new FieldPicture("OAK", null)] });
}
