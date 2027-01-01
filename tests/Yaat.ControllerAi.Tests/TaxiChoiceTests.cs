using Xunit;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Services;
using Yaat.ControllerAi.Waits;
using static Yaat.ControllerAi.Tests.RouteConflictTests;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// The answer to a taxi request, over a search that answers from a table. The asker starts at place 1 and its first choice runs east;
/// the reroute runs north, away from everything on the first. Aircraft taxi at 20 ft/s.
/// </summary>
public class TaxiChoiceTests
{
    private const string Asker = "SWA1";
    private const string Blocker = "UAL1";
    private const string Bystander = "ZZZ9";
    private const string RerouteText = $"rerouted clear of {Blocker}";
    private const string CircleText = $"{RerouteText}; circle of waits";
    private const double FirstAskedAt = 900;
    private const double Now = 1000;

    private static readonly FieldDirection North = new(0, 1);
    private static readonly FieldDirection South = new(0, -1);
    private static readonly TaxiGoal ToRunway30 = new("30", null);
    private static readonly TaxiGoal ToStand29 = new(null, "29");
    private static readonly FieldRoute NothingToDrive = new([], [], 0, 0);

    /// <summary>Against the asker over the second and third legs of its first choice, then off to the north.</summary>
    private static readonly FieldRoute Against = Route((4, 3000, 0), (3, 2000, 0), (2, 1000, 0), (8, 1000, 900));

    private readonly TableOfRoutes _routes = new()
    {
        First = Worded(21, Route((1, 0, 0), (2, 1000, 0), (3, 2000, 0), (4, 3000, 0))),
        Reroute = Worded(22, Route((1, 0, 0), (70, 0, 3000))),
    };
    private readonly WaitGraph _waits = new();
    private readonly AircraftMemory _memory = new();
    private readonly HashSet<int> _reservedTickets = [];
    private readonly Dictionary<string, IssuedRoute> _issued = new(StringComparer.Ordinal);
    private AircraftPicture _asker = At(Asker, 0, 0) with { Facing = North };
    private int _trafficAskedFor;
    private double _reactionSeconds;

    [Fact]
    public void ClearField_TheFirstChoiceIsIssued_ForOneQuestion()
    {
        AssertIssued(_routes.First, "", Choose());

        Assert.Equal((1, 1), (_routes.Asked.Count, _routes.Worded));
        RouteQuery asked = _routes.Asked[0];
        Assert.Equal((Asker, ToRunway30, null), (asked.AircraftId, asked.Goal, asked.BetweenEndsOf));
        Assert.Empty(asked.ForbiddenMoves);
    }

    [Theory]
    [InlineData(4.9, FirstAskedAt, true, true)]
    [InlineData(5.0, FirstAskedAt, true, false)]
    [InlineData(4.9, FirstAskedAt + 1, true, false)]
    [InlineData(4.9, FirstAskedAt, false, false)]
    public void HeldRequest_IsJudgedAgain_AfterFiveSeconds_OrWhenItIsAnotherRequest(double later, double firstAsked, bool sameGoal, bool isReused)
    {
        _routes.Reroute = null;
        AircraftPicture blocker = At(Blocker, 1500, 0);
        var held = TaxiChoice.ForRequest(Question(Now, ToRunway30, blocker), FirstAskedAt, _memory);
        int asked = _routes.Asked.Count;

        var next = TaxiChoice.ForRequest(Question(Now + later, sameGoal ? ToRunway30 : ToStand29, blocker), firstAsked, _memory);

        Assert.IsType<TaxiChoice.Standby>(next);
        Assert.Equal(isReused, ReferenceEquals(held, next));
        Assert.Equal(isReused, _routes.Asked.Count == asked);
        Assert.Equal(isReused ? Now : Now + later, _memory.HeldTaxi?.JudgedAtSeconds);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnswerThatIsNoRememberedStandby_DropsTheOneBefore(bool isReserved)
    {
        _routes.Reroute = null;
        TaxiChoice.ForRequest(Question(Now, ToRunway30, At(Blocker, 1500, 0)), FirstAskedAt, _memory);
        Assert.NotNull(_memory.HeldTaxi);
        if (isReserved)
        {
            _reservedTickets.Add(_routes.First!.Ticket);
        }

        var next = TaxiChoice.ForRequest(Question(Now + 5, ToRunway30), FirstAskedAt, _memory);

        Assert.Equal(isReserved, next is TaxiChoice.Reserved);
        Assert.Equal(!isReserved, next is TaxiChoice.Issue);
        Assert.Null(_memory.HeldTaxi);
    }

    [Fact]
    public void HeadOn_IsReroutedClearOfTheRestOfTheBlockersRoute()
    {
        FieldRoute route = Route((9, 4000, 0), (4, 3000, 0), (3, 2000, 0), (2, 1000, 0), (8, 1000, 900)) with { LegsDriven = 1 };

        AssertIssued(_routes.Reroute, RerouteText, Choose(Driving(Blocker, route)));

        Assert.Equal((2, 2), (_routes.Asked.Count, _routes.Worded));
        AssertReroutedAround((3, 4), (2, 3), (8, 2));
    }

    [Fact]
    public void HeadOn_WithATaxiIssuedAsWell_ForbidsBothOfItsRoutes()
    {
        _issued[Blocker] = new IssuedRoute(Route((60, 5000, 0), (61, 6000, 0)), Now, InFlight: true);

        Choose(Driving(Blocker, Against));

        AssertReroutedAround((3, 4), (2, 3), (8, 2), (61, 60));
    }

    [Fact]
    public void StoppedFacingTheRoute_IsReroutedAroundTheLegItStandsOn()
    {
        AssertIssued(_routes.Reroute, RerouteText, Choose(At(Blocker, 2010, 0)));

        AssertReroutedAround((3, 4), (4, 3));
    }

    [Fact]
    public void Junction_BlocksNothing() =>
        AssertIssued(_routes.First, "", Choose(Driving(Blocker, Route((5, 1000, 1000), (2, 1000, 0), (6, 1000, -1000)))));

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void HeadOnTrafficWithAGiveWayNotBegun_IsLeftOutOnlyWhileItStands(bool rolling, bool holds)
    {
        _routes.Reroute = null;
        AircraftPicture told = Driving(Blocker, Against) with
        {
            Told = [new PendingOrder(OrderKind.Other, Asker, FromAi: false)],
            HeldUpBy = holds ? [new HeldUp(Asker, HoldCause.ToldToGiveWay)] : [],
            Rolling = rolling,
        };

        TaxiChoice choice = Choose(told);

        if (rolling && !holds)
        {
            Assert.Equal($"{Blocker} head-on on the route", Assert.IsType<TaxiChoice.Standby>(choice).Logged);
            return;
        }

        AssertIssued(_routes.First, "", choice);
    }

    [Fact]
    public void HeadOnTrafficToldToWaitForTheAsker_OnlyStandsInTheWay()
    {
        _routes.Reroute = null;
        AircraftPicture told = Driving(Blocker, Against) with { Told = [new PendingOrder(OrderKind.Other, Asker, FromAi: false)] };

        AssertIssued(_routes.First, "", Choose(told));
    }

    /// <summary>Up to 120 s an extra minute is the wider bound; past it, one and a half times is.</summary>
    [Theory]
    [InlineData(100, 160, true)]
    [InlineData(100, 160.1, false)]
    [InlineData(200, 300, true)]
    [InlineData(200, 300.1, false)]
    public void Reroute_IsTakenUpToTheCostBound(double firstSeconds, double rerouteSeconds, bool isTaken)
    {
        double firstFt = firstSeconds * FeetPerSecond;
        _routes.First = Worded(21, Route((1, 0, 0), (4, firstFt, 0)));
        _routes.Reroute = Worded(22, Route((1, 0, 0), (70, 0, rerouteSeconds * FeetPerSecond)));

        AssertRerouted(isTaken, Choose(At(Blocker, firstFt / 2, 0)));
    }

    /// <summary>A nose to the north, and a reroute that sets out 99.9, 100.1, 180 or 150 degrees off it.</summary>
    [Theory]
    [InlineData(PlaceKind.HoldingInPosition, 0.9851093261547739, -0.1719291002794096, true)]
    [InlineData(PlaceKind.HoldingInPosition, 0.9845031799744367, -0.17536672609198697, false)]
    [InlineData(PlaceKind.Stand, 0, -1, true)]
    [InlineData(PlaceKind.HoldingAfterPush, 0.5, -0.8660254037844386, false)]
    public void Reroute_ThatTurnsTheAskerAbout_IsTakenOnlyFromAStand(PlaceKind place, double east, double north, bool isTaken)
    {
        _asker = _asker with { Place = new Place(place, null) };
        _routes.Reroute = _routes.Reroute! with { LeavesToward = new FieldDirection(east, north) };

        AssertRerouted(isTaken, Choose(At(Blocker, 1500, 0)));
    }

    [Theory]
    [InlineData(true, null, null, false)]
    [InlineData(false, "S", null, false)]
    [InlineData(false, "S", "S", true)]
    [InlineData(false, "s", "S", true)]
    public void Reroute_KeepsToTheFlow(bool againstTheFlow, string? rerouteAvoided, string? firstAvoided, bool isTaken)
    {
        _routes.First = _routes.First! with { AvoidedTaxiways = Names(firstAvoided) };
        _routes.Reroute = _routes.Reroute! with { AgainstTheFlow = againstTheFlow, AvoidedTaxiways = Names(rerouteAvoided) };

        AssertRerouted(isTaken, Choose(At(Blocker, 1500, 0)));

        static IReadOnlyList<string> Names(string? name) => (name is null) ? [] : [name];
    }

    [Fact]
    public void Reroute_WithNothingToDrive_IsNotTaken()
    {
        _routes.Reroute = Worded(22, NothingToDrive);

        AssertRerouted(false, Choose(At(Blocker, 1500, 0)));
    }

    [Fact]
    public void Reroute_ThatMeetsAnotherAircraft_IsNotTaken_AndThatOneIsNotWaitedFor() =>
        AssertRerouted(false, Choose(At(Blocker, 1500, 0), At("DAL3", 0, 1500) with { Facing = South }));

    [Fact]
    public void Reroute_IntoAReservedAlley_IsNotTaken()
    {
        _reservedTickets.Add(_routes.Reroute!.Ticket);

        AssertRerouted(false, Choose(At(Blocker, 1500, 0)));
    }

    [Fact]
    public void BlockerThatWaitsOnTheAsker_GetsTheAskerAReroutePastTheBounds()
    {
        _routes.Reroute = Worded(22, Route((1, 0, 0), (70, 0, 90000))) with { LeavesToward = South };

        AssertRerouted(false, Choose(At(Blocker, 1500, 0)));
        _waits.Set("test", Blocker, Asker);
        AssertIssued(_routes.Reroute, CircleText, Choose(At(Blocker, 1500, 0)));
    }

    [Fact]
    public void RerouteWithinTheBounds_IsIssuedPlainly_ThoughTheBlockerWaitsOnTheAsker()
    {
        _waits.Set("test", Blocker, Asker);

        AssertIssued(_routes.Reroute, RerouteText, Choose(At(Blocker, 1500, 0)));
    }

    /// <summary>The blocker waits on the asker by a held request, by yielding, by its orders, and through another aircraft.</summary>
    [Theory]
    [InlineData("request")]
    [InlineData("yields")]
    [InlineData("order")]
    [InlineData("chain")]
    public void IdleBlockerThatWaitsOnTheAsker_IsDrivenUpTo_WhenThereIsNoReroute(string waitsBy)
    {
        _routes.Reroute = null;
        AircraftPicture blocker = At(Blocker, 1500, 0);
        AircraftPicture bystander = At(Bystander, 0, 9000);
        switch (waitsBy)
        {
            case "request":
                _waits.Set("test", Blocker, Asker);
                break;
            case "yields":
                blocker = blocker with { HeldUpBy = [new HeldUp(Asker, HoldCause.Yields)] };
                break;
            case "order":
                blocker = blocker with
                {
                    Told = [new PendingOrder(OrderKind.Taxi, null, FromAi: true), new PendingOrder(OrderKind.Other, Asker, false)],
                };
                break;
            default:
                blocker = blocker with { HeldUpBy = [new HeldUp(Bystander, HoldCause.ToldToGiveWay)] };
                bystander = bystander with { Told = [new PendingOrder(OrderKind.Other, Asker, FromAi: false)] };
                break;
        }

        AssertIssued(_routes.First, "", Choose(blocker, bystander));
    }

    [Fact]
    public void HeadOnBlockerThatWaitsOnTheAsker_IsACircleThatNeverEnds()
    {
        _routes.Reroute = null;
        _waits.Set("test", Blocker, Asker);

        AssertNeverEnds($"{Blocker} head-on on the route", Choose(Driving(Blocker, Against)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeadOnRollingBlockerWithAGiveWayNotBegun_IsStoodByFor_InNoCircle(bool hasReroute)
    {
        _routes.Reroute = hasReroute ? Worded(22, Route((1, 0, 0), (70, 0, 90000))) with { LeavesToward = South } : null;
        AircraftPicture told = Driving(Blocker, Against) with { Told = [new PendingOrder(OrderKind.Other, Asker, FromAi: false)], Rolling = true };

        TaxiChoice.Standby standby = Assert.IsType<TaxiChoice.Standby>(Choose(told));

        Assert.Equal(($"{Blocker} head-on on the route", null), (standby.Logged, standby.NeverEnds));
    }

    /// <summary>The blocker waits on a third aircraft, and that one on the asker by an order not begun or by what holds it up.</summary>
    [Theory]
    [InlineData("order", false, true)]
    [InlineData("order", true, false)]
    [InlineData("told", false, true)]
    [InlineData("told", true, true)]
    [InlineData("yields", false, true)]
    [InlineData("yields", true, true)]
    public void ChainToTheAsker_CountsAnOrderNotBegunOnlyWhileItsAircraftStands(string waitsBy, bool rolling, bool isCircle)
    {
        _routes.Reroute = null;
        AircraftPicture blocker = At(Blocker, 1500, 0) with { HeldUpBy = [new HeldUp(Bystander, HoldCause.Yields)] };
        AircraftPicture bystander = At(Bystander, 0, 9000) with { Rolling = rolling };
        bystander =
            (waitsBy == "order")
                ? bystander with
                {
                    Told = [new PendingOrder(OrderKind.Other, Asker, FromAi: false)],
                }
                : bystander with
                {
                    HeldUpBy = [new HeldUp(Asker, (waitsBy == "told") ? HoldCause.ToldToGiveWay : HoldCause.Yields)],
                };

        TaxiChoice choice = Choose(blocker, bystander);

        if (isCircle)
        {
            AssertIssued(_routes.First, "", choice);
            return;
        }

        Assert.Null(Assert.IsType<TaxiChoice.Standby>(choice).NeverEnds);
    }

    [Theory]
    [InlineData(AskKind.TaxiOut)]
    [InlineData(AskKind.TaxiIn)]
    public void BlockerThatWaitsOnTheAskerAndAsksToTaxi_IsACircleThatNeverEnds(AskKind asks)
    {
        _routes.Reroute = null;
        _waits.Set("test", Blocker, Asker);

        AssertNeverEnds($"{Blocker} stopped on the route", Choose(At(Blocker, 1500, 0) with { Ask = new PilotAsk(asks) }));
    }

    [Theory]
    [InlineData(PlaceKind.Pushing)]
    [InlineData(PlaceKind.HoldingAfterPush)]
    public void PushedBlockerThatWaitsOnTheAsker_IsNeverDrivenUpTo_AndTheCircleNeverEnds(PlaceKind kind)
    {
        _routes.Reroute = null;
        _waits.Set("test", Blocker, Asker);

        AssertNeverEnds($"{Blocker} stopped on the route", Choose(At(Blocker, 1500, 0) with { Place = new Place(kind, null) }));
    }

    [Fact]
    public void OnlyOneOfTwoBlockersWaitsOnTheAsker_IsACircleThatNeverEnds()
    {
        _routes.Reroute = null;
        _waits.Set("test", Blocker, Asker);

        AssertNeverEnds($"{Blocker} stopped on the route, DAL3 stopped on the route", Choose(At(Blocker, 500, 0), At("DAL3", 1500, 0)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OneBlocker_IsTheTrafficOnTheRoute_WithARouteOrWithout(bool hasRoute)
    {
        _routes.Reroute = null;

        TaxiChoice.Standby standby = Assert.IsType<TaxiChoice.Standby>(Choose(hasRoute ? Driving(Blocker, Against) : At(Blocker, 1500, 0)));

        Assert.Equal((StandbyCause.TrafficOnRoute, hasRoute, null), (standby.Cause, standby.BlockerHasRoute, standby.NeverEnds));
        Assert.Equal([Blocker], standby.Blockers);
        Assert.Equal($"{Blocker} {(hasRoute ? "head-on" : "stopped")} on the route", standby.Logged);
    }

    [Fact]
    public void StoppedBlockerWithARoute_IsWaitedForAsOneThatHasARoute()
    {
        _routes.Reroute = null;
        AircraftPicture blocker = At(Blocker, 1500, 0) with { Route = Route((5, 1500, 0), (8, 1500, 900)) };

        TaxiChoice.Standby standby = Assert.IsType<TaxiChoice.Standby>(Choose(blocker));

        Assert.True(standby.BlockerHasRoute);
        Assert.Equal($"{Blocker} stopped on the route", standby.Logged);
    }

    /// <summary>
    /// The blocker drives the shared pavement for the first 100 s. The asker reaches it 50 s after it starts, which is the reaction time
    /// from now, so the two passages are within 60 s of each other only while the reaction time is under 110 s.
    /// </summary>
    [Theory]
    [InlineData(100, true)]
    [InlineData(120, false)]
    public void HeadOn_IsTimedFromWhenTheAskerWillStart(double reactionSeconds, bool isBlocked)
    {
        _routes.Reroute = null;
        _reactionSeconds = reactionSeconds;

        TaxiChoice choice = Choose(Driving(Blocker, Against));

        if (isBlocked)
        {
            Assert.Equal($"{Blocker} head-on on the route", Assert.IsType<TaxiChoice.Standby>(choice).Logged);
            return;
        }

        AssertIssued(_routes.First, "", choice);
    }

    [Fact]
    public void SeveralBlockers_AreListedAlongTheRoute_ThenById()
    {
        _routes.Reroute = null;

        TaxiChoice.Standby standby = Assert.IsType<TaxiChoice.Standby>(
            Choose(At("AAL9", 2500, 0), At("DAL3", 1400, 0), At("BAW2", 1500, 0), Driving(Blocker, Against))
        );

        Assert.Equal((StandbyCause.SeveralOnRoute, false, null), (standby.Cause, standby.BlockerHasRoute, standby.NeverEnds));
        Assert.Equal(["BAW2", "DAL3", Blocker, "AAL9"], standby.Blockers);
        Assert.Equal("BAW2 stopped on the route, DAL3 stopped on the route, UAL1 head-on on the route, AAL9 stopped on the route", standby.Logged);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AskerWithNothingToDrive_IsIssuedTheTaxi_ReservedAlleyOrNot(bool isReserved)
    {
        _routes.First = Worded(21, NothingToDrive);
        if (isReserved)
        {
            _reservedTickets.Add(21);
        }

        AssertIssued(_routes.First, "", Choose(At(Blocker, 100, 0)));
        Assert.Equal(0, _trafficAskedFor);
    }

    [Fact]
    public void FirstChoiceIntoAReservedAlley_WaitsForIt_AndAsksForNoTraffic()
    {
        _reservedTickets.Add(_routes.First!.Ticket);

        Assert.IsType<TaxiChoice.Reserved>(Choose(At(Blocker, 1500, 0)));

        Assert.Equal((1, 0), (_routes.Asked.Count, _trafficAskedFor));
    }

    [Theory]
    [InlineData(false, true, "30")]
    [InlineData(true, true, "30")]
    [InlineData(true, false, "@29")]
    public void NoRouteInWords_WaitsForNobody_AndNeverEnds(bool isFound, bool toTheRunway, string goal)
    {
        _routes.First = null;
        _routes.FindsWhatHasNoWords = isFound;

        var choice = TaxiChoice.Of(Question(Now, toTheRunway ? ToRunway30 : ToStand29, At(Blocker, 1500, 0)));

        TaxiChoice.Standby standby = Assert.IsType<TaxiChoice.Standby>(choice);
        Assert.Equal((StandbyCause.NoRoute, false), (standby.Cause, standby.BlockerHasRoute));
        Assert.Empty(standby.Blockers);
        Assert.Equal($"no taxi route in words to {goal}", standby.Logged);
        Assert.Equal($"Taxi request has no taxi route in words to {goal}", standby.NeverEnds);
        Assert.Equal((1, isFound ? 1 : 0), (_routes.Asked.Count, _routes.Worded));
    }

    private TaxiChoice Choose(params AircraftPicture[] others) => TaxiChoice.Of(Question(Now, ToRunway30, others));

    private TaxiQuestion Question(double now, TaxiGoal goal, params AircraftPicture[] others)
    {
        TrafficPicture picture = Pictures.Traffic(now, [], [.. others.Append(_asker).OrderBy(aircraft => aircraft.Id, StringComparer.Ordinal)]) with
        {
            Fields = [new FieldPicture("OAK", null)],
            ReactionSeconds = _reactionSeconds,
        };
        PictureCheck.Check(picture);
        return new TaxiQuestion
        {
            Asker = _asker,
            Goal = goal,
            Traffic = picture,
            Routes = _routes,
            IssuedTo = IssuedTo,
            Waits = _waits,
            EntersReservedAlley = route => _reservedTickets.Contains(route.Ticket),
        };
    }

    private IssuedRoute? IssuedTo(string id)
    {
        _trafficAskedFor++;
        return _issued.GetValueOrDefault(id);
    }

    private static AircraftPicture Driving(string id, FieldRoute route)
    {
        FieldPoint start = route.Legs[route.LegsDriven].Shape[0];
        return At(id, start.EastFt, start.NorthFt) with { Route = route with { StartsInSeconds = 0 } };
    }

    private static WordedRoute Worded(int ticket, FieldRoute route) =>
        new()
        {
            Ticket = ticket,
            Taxiways = ["T"],
            Route = route,
            AgainstTheFlow = false,
            AvoidedTaxiways = [],
            LeavesToward = (route.Legs.Count == 0) ? null : North,
            HoldShortOf = null,
        };

    private static void AssertIssued(WordedRoute? route, string why, TaxiChoice choice)
    {
        TaxiChoice.Issue issue = Assert.IsType<TaxiChoice.Issue>(choice);
        Assert.Same(route, issue.Route);
        Assert.Equal(why, issue.Why);
    }

    /// <summary>The reroute is issued, or the asker stands by for the one blocker of its first choice in a wait that ends.</summary>
    private void AssertRerouted(bool isTaken, TaxiChoice choice)
    {
        if (isTaken)
        {
            AssertIssued(_routes.Reroute, RerouteText, choice);
            return;
        }

        TaxiChoice.Standby standby = Assert.IsType<TaxiChoice.Standby>(choice);
        Assert.Equal([Blocker], standby.Blockers);
        Assert.Null(standby.NeverEnds);
    }

    private void AssertReroutedAround(params (int From, int To)[] forbidden)
    {
        RouteQuery asked = _routes.Asked[1];
        Assert.Equal((Asker, ToRunway30, _routes.First!.Ticket), (asked.AircraftId, asked.Goal, asked.BetweenEndsOf));
        Assert.Equal(forbidden.Order(), asked.ForbiddenMoves.Order());
    }

    private static void AssertNeverEnds(string logged, TaxiChoice choice)
    {
        TaxiChoice.Standby standby = Assert.IsType<TaxiChoice.Standby>(choice);
        Assert.Equal(logged, standby.Logged);
        Assert.Equal($"Taxi request held in a circle of waits: {logged}", standby.NeverEnds);
    }

    /// <summary>Gives the first choice to a question from where the aircraft stands and the reroute to one between an earlier route's ends.</summary>
    private sealed class TableOfRoutes : IRouteSearch
    {
        private const int FirstFound = 11;
        private const int RerouteFound = 12;

        public WordedRoute? First { get; set; }

        public WordedRoute? Reroute { get; set; }

        /// <summary>A route missing from the table is found, and has no words.</summary>
        public bool FindsWhatHasNoWords { get; set; }

        public List<RouteQuery> Asked { get; } = [];

        public int Worded { get; private set; }

        public RouteInMind? Find(RouteQuery query)
        {
            Asked.Add(query);
            bool isFirst = query.BetweenEndsOf is null;
            WordedRoute? worded = isFirst ? First : Reroute;
            return ((worded is null) && !FindsWhatHasNoWords) ? null : new RouteInMind(isFirst ? FirstFound : RerouteFound, NothingToDrive);
        }

        public WordedRoute? Word(RouteInMind route)
        {
            Worded++;
            return (route.Ticket == FirstFound) ? First : Reroute;
        }
    }
}
