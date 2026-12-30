using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>What the core refuses in a picture's fields and routes.</summary>
public class PictureCheckTests
{
    private static readonly AircraftPicture Taxiing = Pictures.Taxiing("AAL1", 2500);

    /// <summary>The taxiing aircraft with everything given that a host may leave out.</summary>
    private static readonly AircraftPicture Whole = Taxiing.WithRoute(route =>
        route with
        {
            StartsInSeconds = 0,
            LegLeftFt = 500,
            CornerLeftFt = 100,
        }
    ) with
    {
        Kind = Taxiing.Kind with { LengthFt = 129, WingspanFt = 117, TaxiSpeedKts = 30 },
        Position = new FieldPoint(100, -200),
        Facing = new FieldDirection(0, 1),
    };

    private static readonly DepartureRow ClearedDeparture = new()
    {
        AircraftId = "A",
        HeldForRelease = false,
        SuperOrHeavyInMotion = false,
        CrossingLeft = false,
        InPosition = false,
        LiningUp = false,
        SecondsToBar = 0,
        SeparationAfterRoll = new SeparationAfterRoll(30, 35, 40),
    };

    private static readonly LandingLeader.ArrivalAhead LandingAhead = new(
        "A",
        DistanceNm: 2,
        SecondsToThreshold: 50,
        LatestSeconds: 60,
        LandingIntervalSeconds: 75,
        ClearedToLand: true,
        WillNotLandFullStop: false
    );

    private static readonly LandingQuestion Landing = new()
    {
        NowSeconds = 1000,
        LagSeconds = 5,
        Follower = new LandingRow("FOLLOWER", RunwayCategory.III, SecondsToThreshold: 100, DistanceNm: 4),
        RunwayEnd = "28R",
        Ahead = [new LandingLeader.ClearedDeparture(ClearedDeparture, SecondsSinceCleared: 0)],
        Surface = [OnSurface("S")],
        CrossingClaimants = [],
        Opposite = [],
    };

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

    [Fact]
    public void WholeAircraft_Passes()
    {
        Check(Whole);
        Check(Whole with { HeldUpBy = [new HeldUp("DAL2", HoldCause.Yields), new HeldUp("DAL2", HoldCause.ToldToGiveWay)] });
    }

    [Theory]
    [InlineData("held up by ids out of order")]
    [InlineData("held up by causes out of order")]
    [InlineData("held up by one twice")]
    [InlineData("a length that is no number")]
    [InlineData("a wingspan that is no number")]
    [InlineData("a taxi speed that is no number")]
    [InlineData("a place that is no number east")]
    [InlineData("a place that is no number north")]
    [InlineData("a facing that is no number east")]
    [InlineData("a facing that is no number north")]
    [InlineData("a start that is no number")]
    [InlineData("a leg left that is no number")]
    [InlineData("a corner left that is no number")]
    [InlineData("a place and no facing")]
    [InlineData("a facing and no place")]
    [InlineData("a place and a route and no taxi speed")]
    [InlineData("a route and a taxi speed below zero")]
    public void UnsoundAircraft_Throws(string why)
    {
        var yields = new HeldUp("DAL2", HoldCause.Yields);
        AircraftPicture aircraft = why switch
        {
            "held up by ids out of order" => Whole with { HeldUpBy = [yields, yields with { By = "AAL2" }] },
            "held up by causes out of order" => Whole with { HeldUpBy = [yields with { Cause = HoldCause.ToldToGiveWay }, yields] },
            "held up by one twice" => Whole with { HeldUpBy = [yields, yields] },
            "a length that is no number" => Whole with { Kind = Whole.Kind with { LengthFt = double.NaN } },
            "a wingspan that is no number" => Whole with { Kind = Whole.Kind with { WingspanFt = double.PositiveInfinity } },
            "a taxi speed that is no number" => Whole with { Kind = Whole.Kind with { TaxiSpeedKts = double.NaN } },
            "a place that is no number east" => Whole with { Position = new FieldPoint(double.NaN, 0) },
            "a place that is no number north" => Whole with { Position = new FieldPoint(0, double.NegativeInfinity) },
            "a facing that is no number east" => Whole with { Facing = new FieldDirection(double.NaN, 0) },
            "a facing that is no number north" => Whole with { Facing = new FieldDirection(0, double.NaN) },
            "a start that is no number" => Whole.WithRoute(route => route with { StartsInSeconds = double.PositiveInfinity }),
            "a leg left that is no number" => Whole.WithRoute(route => route with { LegLeftFt = double.NaN }),
            "a corner left that is no number" => Whole.WithRoute(route => route with { CornerLeftFt = double.NaN }),
            "a place and no facing" => Whole with { Facing = null },
            "a facing and no place" => Whole with { Position = null },
            "a place and a route and no taxi speed" => Whole with { Kind = Whole.Kind with { TaxiSpeedKts = 0 } },
            "a route and a taxi speed below zero" => Taxiing with { Kind = Taxiing.Kind with { TaxiSpeedKts = -1 } },
            _ => throw new ArgumentOutOfRangeException(nameof(why), why, "Not a case of this test"),
        };

        Assert.Throws<ArgumentException>(() => Check(aircraft));
    }

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(0, double.NegativeInfinity)]
    public void NearestNodeThatIsNoNumber_Throws_OnceItIsLookedUp(double eastFt, double northFt)
    {
        var node = new Lazy<MapNode?>(() => new MapNode(7, new FieldPoint(eastFt, northFt)));
        AircraftPicture aircraft = Whole with { NearestNode = node };

        Check(aircraft);
        Assert.False(node.IsValueCreated);

        _ = node.Value;
        Assert.Throws<ArgumentException>(() => Check(aircraft));
    }

    [Theory]
    [InlineData(50, 50, true)]
    [InlineData(50, 58, true)]
    [InlineData(-30, -30, true)]
    [InlineData(58, 50, false)]
    [InlineData(double.NaN, 50, false)]
    [InlineData(50, double.PositiveInfinity, false)]
    public void Ask_IsHeardNoEarlierThanItIsMade_AtTimesThatAreNumbers(double firstAsked, double heard, bool sound)
    {
        AircraftPicture aircraft = Whole with
        {
            Ask = new PilotAsk(AskKind.TaxiOut) { FirstAskedAtSeconds = firstAsked, HeardAtSeconds = heard },
        };

        if (sound)
        {
            Check(aircraft);
        }
        else
        {
            Assert.Throws<ArgumentException>(() => Check(aircraft));
        }
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void ReactionThatIsNoNumber_Throws(double seconds) =>
        Assert.Throws<ArgumentException>(() => PictureCheck.Check(Pictures.Traffic(600, [], []) with { ReactionSeconds = seconds }));

    [Fact]
    public void SoundLandingQuestion_Passes()
    {
        PictureCheck.Check(Landing);
        PictureCheck.Check(Landing with { NowSeconds = -10, Follower = Landing.Follower with { SecondsToThreshold = null, DistanceNm = null } });
        PictureCheck.Check(Landing with { CrossingClaimants = ["A", "S"], Opposite = [Opposite("A"), Opposite("S")] });
    }

    [Theory]
    [InlineData("B", "A")]
    [InlineData("A", "A")]
    public void LandingListThatIsUnsortedOrRepeatsAnAircraft_Throws(string first, string second)
    {
        LandingQuestion empty = Landing with { Ahead = [], Surface = [] };

        AssertRefused(empty with { Ahead = [new LandingLeader.InPosition(first), new LandingLeader.InPosition(second)] });
        AssertRefused(empty with { Surface = [OnSurface(first), OnSurface(second)] });
        AssertRefused(empty with { CrossingClaimants = [first, second] });
        AssertRefused(empty with { Opposite = [Opposite(first), Opposite(second)] });
    }

    [Fact]
    public void FollowerInAListOfItsOwnLanding_ThrowsNamingIt()
    {
        string id = Landing.Follower.AircraftId;
        LandingQuestion empty = Landing with { Ahead = [], Surface = [] };

        Assert.Contains(id, AssertRefused(empty with { Ahead = [new LandingLeader.InPosition(id)] }).Message, StringComparison.Ordinal);
        Assert.Contains(id, AssertRefused(empty with { Surface = [OnSurface(id)] }).Message, StringComparison.Ordinal);
        Assert.Contains(id, AssertRefused(empty with { CrossingClaimants = [id] }).Message, StringComparison.Ordinal);
        Assert.Contains(id, AssertRefused(empty with { Opposite = [Opposite(id)] }).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AircraftAheadThatIsAlsoOnTheSurface_Throws() => AssertRefused(Landing with { Surface = [OnSurface("A")] });

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-1)]
    public void LandingFigureThatIsNoNumberOrBelowZero_Throws(double number)
    {
        AssertRefused(Landing with { LagSeconds = number });
        AssertRefused(Landing with { Follower = Landing.Follower with { SecondsToThreshold = number } });
        AssertRefused(Landing with { Follower = Landing.Follower with { DistanceNm = number } });
        AssertRefused(Landing with { Surface = [OnSurface("S") with { ClearSeconds = number }] });
        AssertRefused(WithAhead(new LandingLeader.RollingDeparture("A", number)));
        AssertRefused(WithAhead(LandingAhead with { DistanceNm = number }));
        AssertRefused(WithAhead(LandingAhead with { SecondsToThreshold = number }));
        AssertRefused(WithAhead(LandingAhead with { LatestSeconds = number }));
        AssertRefused(WithAhead(LandingAhead with { LandingIntervalSeconds = number }));
        AssertRefused(WithDeparture(ClearedDeparture with { SecondsToBar = number }));
        AssertRefused(WithDeparture(ClearedDeparture with { SeparationAfterRoll = new SeparationAfterRoll(number, 35, 40) }));
        AssertRefused(WithDeparture(ClearedDeparture with { SeparationAfterRoll = new SeparationAfterRoll(30, number, 40) }));
        AssertRefused(WithDeparture(ClearedDeparture with { SeparationAfterRoll = new SeparationAfterRoll(30, 35, number) }));
        AssertRefused(WithAhead(new LandingLeader.ClearedDeparture(ClearedDeparture, number)));
        LeaderWake wake = Opposite("O").Wake;
        AssertRefused(WithOpposite(wake with { Awaited = Leaders.Parallel(number) }));
        AssertRefused(WithOpposite(wake with { AwaitedFromOtherEnd = Leaders.Parallel(number) }));
        AssertRefused(WithOpposite(wake with { Departed = Leaders.FromOtherEnd(Leaders.Parallel(number), 0) }));
    }

    [Fact]
    public void ClearedDepartureInPositionAndNotLiningUp_ThrowsNamingInPosition()
    {
        DepartureRow inPosition = ClearedDeparture with { InPosition = true };

        ArgumentException refused = AssertRefused(WithDeparture(inPosition));

        Assert.Contains(nameof(LandingLeader.InPosition), refused.Message, StringComparison.Ordinal);
        PictureCheck.Check(WithDeparture(inPosition with { LiningUp = true }));
    }

    /// <summary>These may be below zero: they are times on the host's clock, or say how long ago something was.</summary>
    [Fact]
    public void LandingTimeOnTheHostsClock_ThrowsOnlyWhenItIsNoNumber()
    {
        LeaderWake wake = Opposite("O").Wake;

        AssertRefused(Landing with { NowSeconds = double.NaN });
        AssertRefused(WithOpposite(wake with { Departed = Leaders.FromOtherEnd(Leaders.Same, double.NaN) }));
        AssertRefused(Landing with { Opposite = [Opposite("O") with { Ahead = new LeaderSpacing(double.NaN) }] });
        PictureCheck.Check(WithOpposite(wake with { Departed = Leaders.FromOtherEnd(Leaders.Same, -1) }));
        PictureCheck.Check(Landing with { Opposite = [Opposite("O") with { Ahead = new LeaderSpacing(-1) }] });
    }

    private static LandingQuestion WithAhead(LandingLeader leader) => Landing with { Ahead = [leader] };

    private static LandingQuestion WithDeparture(DepartureRow departure) =>
        WithAhead(new LandingLeader.ClearedDeparture(departure, SecondsSinceCleared: 0));

    private static LandingQuestion WithOpposite(LeaderWake wake) => Landing with { Opposite = [Leaders.Row(wake)] };

    private static SurfaceUse OnSurface(string id) => new(id, SurfaceUseKind.LanderOnPavement, TurningOff: false, ClearSeconds: 20);

    private static LeaderRow Opposite(string id) => Leaders.Row(Leaders.Wake(id, WakeCategory.F));

    private static ArgumentException AssertRefused(LandingQuestion question) => Assert.Throws<ArgumentException>(() => PictureCheck.Check(question));

    private static List<RouteLeg> WithSecondLegTo(FieldRoute route, double endFt) => [route.Legs[0], new RouteLeg(20, endFt), route.Legs[2]];

    private static void Check(AircraftPicture aircraft) =>
        PictureCheck.Check(Pictures.Traffic(600, [], [aircraft]) with { Fields = [new FieldPicture("OAK", null)] });
}
