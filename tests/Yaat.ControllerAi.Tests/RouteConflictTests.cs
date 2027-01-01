using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// How a taxi route about to be issued meets the other aircraft on the ground. Every aircraft here taxis at 20 ft/s and is 100 ft long
/// and wide unless a test says otherwise; the asker's route runs east along the axis.
/// </summary>
public class RouteConflictTests
{
    private const string Field = "OAK";
    internal const double FeetPerSecond = 20;
    private const double Now = 1000;

    private static readonly FieldDirection West = new(-1, 0);

    private static readonly AircraftPicture Asker = At("SWA1", 0, 0);

    /// <summary>From place 1 past 2 and 3 to 4, 1,000 ft each: the asker is at 2 after 50 s, at 3 after 100 s.</summary>
    private static readonly FieldRoute Candidate = Route((1, 0, 0), (2, 1000, 0), (3, 2000, 0), (4, 3000, 0));

    [Fact]
    public void OppositeWays_IsAHeadOn_WhereTheSharedPavementBegins()
    {
        RouteTraffic other = Driving("UAL1", Route((4, 3000, 0), (3, 2000, 0), (2, 1000, 0), (8, 1000, 900)));

        AssertOne(RouteConflictKind.HeadOn, 1000, Find(other));
    }

    [Fact]
    public void PavementBehindTheTraffic_NeverCounts()
    {
        FieldRoute route = Route((4, 3000, 0), (3, 2000, 0), (2, 1000, 0), (8, 1000, 900)) with { LegsDriven = 2 };

        Assert.Empty(Find(Driving("UAL1", route)));
    }

    [Fact]
    public void SameWay_IsNoConflict() => Assert.Empty(Find(Driving("UAL1", Route((2, 1000, 0), (3, 2000, 0), (4, 3000, 0)))));

    /// <summary>
    /// The traffic meets the asker on the far pavement and drives the near one long after. Only as one stretch is the near one a
    /// head-on too.
    /// </summary>
    [Theory]
    [InlineData(299, 0)]
    [InlineData(300, 1300)]
    public void OpposingPavement_IsOneStretch_WithLessThan300FtBetween(double gapFt, double alongFt)
    {
        FieldRoute candidate = Route((1, 0, 0), (2, 1000, 0), (3, 1000 + gapFt, 0), (4, 2000 + gapFt, 0));
        FieldRoute route = Route((4, 2000 + gapFt, 0), (3, 1000 + gapFt, 0), (20, 1000 + gapFt, 10000), (2, 1000, 0), (1, 0, 0));

        AssertOne(RouteConflictKind.HeadOn, alongFt, Find(candidate, Driving("UAL1", route, startsInSeconds: 100)));
    }

    /// <summary>On the pavement both drive the asker is from 50 s to 100 s, and the traffic for 50 s from its start.</summary>
    [Theory]
    [InlineData(0, 159, true)]
    [InlineData(0, 161, false)]
    [InlineData(59, 0, true)]
    [InlineData(61, 0, false)]
    public void HeadOn_CountsWithin60SecondsOfEachOther(double askerStarts, double trafficStarts, bool isConflict)
    {
        RouteTraffic other = Driving("UAL1", Route((3, 2000, 0), (2, 1000, 0)), trafficStarts);

        IReadOnlyList<RouteConflict> found = RouteConflicts.Find(Asker, Candidate, [other], askerStarts);

        Assert.Equal(isConflict, found.Count == 1);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void HeadOn_IsAssumed_PastABarTheTrafficIsNotCleared(bool isCleared, bool isConflict)
    {
        FieldRoute route = Route((30, 2000, 1000), (3, 2000, 0), (2, 1000, 0)) with
        {
            Bars = [new RouteBar(0, new HoldBar(3, BarKind.Taxiway, isCleared))],
        };

        Assert.Equal(isConflict, Find(Driving("UAL1", route, startsInSeconds: 900)).Count == 1);
    }

    /// <summary>
    /// The asker is at place 2 after 50 s, and so is the traffic when both start now. The asker's 100 ft take 5 s to pull clear, and 30 s
    /// more are left: 35 s ahead of the traffic, and 60 s behind it.
    /// </summary>
    [Theory]
    [InlineData(0, 34.9, true)]
    [InlineData(0, 35.1, false)]
    [InlineData(59.9, 0, true)]
    [InlineData(60.1, 0, false)]
    public void Junction_CountsUntilTheAskerIsClearAhead_AndWithin60SecondsBehind(double askerStarts, double trafficStarts, bool isConflict)
    {
        IReadOnlyList<RouteConflict> found = RouteConflicts.Find(Asker, Candidate, [Driving("UAL1", Across(), trafficStarts)], askerStarts);

        if (isConflict)
        {
            AssertOne(RouteConflictKind.Junction, 1000, found);
        }
        else
        {
            Assert.Empty(found);
        }
    }

    /// <summary>The asker is at place 2 50 s after it starts, and the traffic 50 s after it does. A head-on counts however far off it is.</summary>
    [Theory]
    [InlineData(70, true)]
    [InlineData(70.1, false)]
    public void Junction_CountsOnlyWhereTheAskerIsWithin120Seconds(double startsInSeconds, bool isConflict)
    {
        RouteTraffic across = Driving("UAL1", Across(), startsInSeconds);
        RouteTraffic against = Driving("UAL1", Route((3, 2000, 0), (2, 1000, 0)), 1000);

        Assert.Equal(isConflict, RouteConflicts.Find(Asker, Candidate, [across], startsInSeconds).Count == 1);
        AssertOne(RouteConflictKind.HeadOn, 1000, RouteConflicts.Find(Asker, Candidate, [against], 1000));
    }

    /// <summary>
    /// The asker takes the curve from place 2 to 4 that cuts the corner at 9, and the traffic, already past 2, goes over the corner. Ahead
    /// of the asker on the same way in and out it only leads; on to another place it crosses, and so it does from another side into the
    /// last place both pass before they meet again, which is the corner where the asker's curve names one.
    /// </summary>
    [Theory]
    [InlineData("same way", true, false)]
    [InlineData("same way", false, false)]
    [InlineData("came from elsewhere", true, false)]
    [InlineData("came from elsewhere", false, true)]
    [InlineData("leaves elsewhere", true, true)]
    [InlineData("leaves elsewhere", false, true)]
    public void TrafficThatTakesTheSquareCornerOfTheAskersCurve_OnlyLeads(string how, bool cornerIsNamed, bool isConflict)
    {
        FieldRoute candidate = Route((1, 0, 0), (2, 1000, 0), (4, 1100, -100), (5, 1100, -1000));
        candidate = cornerIsNamed ? WithCorner(candidate, leg: 1) : candidate;
        (int Node, double EastFt, double NorthFt) before = (how == "came from elsewhere") ? (7, 1000, 1000) : (1, 0, 0);
        (int Node, double EastFt, double NorthFt) after = (how == "leaves elsewhere") ? (8, 2000, -100) : (5, 1100, -1000);
        FieldRoute squareCorner = Route(before, (2, 1000, 0), (9, 1100, 0), (4, 1100, -100), after) with { LegsDriven = 1 };

        Assert.Equal(isConflict, Find(candidate, Driving("UAL1", squareCorner)).Count == 1);
    }

    /// <summary>800 ft take 40 s to pull clear, and 30 s more are left: 70 s behind a long aircraft, and still 35 s ahead of it.</summary>
    [Theory]
    [InlineData(true, false, 69.9, true)]
    [InlineData(true, false, 70.1, false)]
    [InlineData(false, true, 34.9, true)]
    [InlineData(false, true, 35.1, false)]
    public void Junction_LeavesALongAircraftTheTimeToPullClear(bool askerIsLong, bool trafficIsLong, double trafficStarts, bool isConflict)
    {
        AircraftPicture asker = askerIsLong ? Long(Asker) : Asker;
        RouteTraffic other = Driving("UAL1", Across(), trafficStarts);
        other = trafficIsLong ? other with { Aircraft = Long(other.Aircraft) } : other;

        Assert.Equal(isConflict, RouteConflicts.Find(asker, Candidate, [other], 0).Count == 1);
    }

    /// <summary>The ramp is no controller's to sort out; the next place both pass counts.</summary>
    [Fact]
    public void Junction_OffTheMovementArea_IsNoConflict()
    {
        FieldRoute offAtTwo = Candidate with { Legs = [Candidate.Legs[0] with { EndsOffMovementArea = true }, .. Candidate.Legs.Skip(1)] };
        FieldRoute corner = WithCorner(Candidate, leg: 1);
        FieldRoute offAtTheCorner = corner with { Legs = [.. corner.Legs.Select(leg => leg with { CornerOffMovementArea = true })] };
        RouteTraffic overTheCorner = Driving("UAL1", Route((5, 1100, 1100), (9, 1100, 0), (6, 1100, -1000)));
        RouteTraffic overBoth = Driving("UAL1", Route((5, 1000, 1000), (2, 1000, 0), (6, 1500, 500), (3, 2000, 0), (7, 2000, -1000)));

        Assert.Empty(Find(offAtTwo, Driving("UAL1", Across())));
        Assert.Empty(Find(offAtTheCorner, overTheCorner));
        AssertOne(RouteConflictKind.Junction, 2000, Find(offAtTwo, overBoth));
    }

    [Fact]
    public void PlaceEnteredFromTheSameSide_IsNoJunction() => Assert.Empty(Find(Driving("UAL1", Route((1, 0, 0), (2, 1000, 0), (6, 1000, -1000)))));

    [Fact]
    public void CurvedLeg_PassesTheCornerItCuts_BeforeItsEnd()
    {
        FieldRoute candidate = WithCorner(Candidate, leg: 1);
        FieldRoute acrossTheCorner = Route((5, 1100, 1100), (9, 1100, 0), (6, 1100, -1000));
        FieldRoute pastBoth = Route((5, 1100, 1100), (9, 1100, 0), (3, 2000, 0), (6, 2000, -1000));

        Assert.Empty(Find(Driving("UAL1", acrossTheCorner)));
        AssertOne(RouteConflictKind.Junction, 1100, Find(candidate, Driving("UAL1", acrossTheCorner)));
        AssertOne(RouteConflictKind.Junction, 1100, Find(candidate, Driving("UAL1", pastBoth)));
    }

    [Fact]
    public void CurvedFirstLeg_MeasuresTheCornerFromTheAircraft()
    {
        FieldRoute candidate = WithCorner(Candidate, leg: 0);
        RouteTraffic other = Driving("UAL1", Route((5, 100, 500), (9, 100, 0), (6, 100, -1000)));

        AssertOne(RouteConflictKind.Junction, 40, Find(candidate with { CornerLeftFt = 40 }, other));
        Assert.Throws<ArgumentException>(() => Find(candidate, other));
    }

    [Theory]
    [InlineData(0.0174524, 0.9998477, false)] // 89 degrees off the route's direction
    [InlineData(0.0, 1.0, false)]
    [InlineData(-0.0174524, 0.9998477, true)] // 91 degrees
    public void StandingTraffic_OccupiesTheTaxiway_OnlyWhenItFacesAgainstTheRoute(double east, double north, bool isConflict)
    {
        AircraftPicture other = At("UAL1", 1500, 0) with { Facing = new FieldDirection(east, north) };

        AssertOccupied(isConflict, Find(new RouteTraffic(other, null)));
    }

    /// <summary>Half of both spans and 25 ft: 125 ft for two aircraft 100 ft wide.</summary>
    [Theory]
    [InlineData(124.9, true)]
    [InlineData(125.0, false)]
    public void StandingTraffic_OccupiesTheTaxiway_OnlyWithinItsWingtips(double asideFt, bool isConflict) =>
        AssertOccupied(isConflict, Find(new RouteTraffic(At("UAL1", 1500, asideFt), null)));

    [Fact]
    public void StandingTraffic_OnTheRamp_OccupiesNothing() =>
        Assert.Empty(Find(new RouteTraffic(At("UAL1", 1500, 0) with { OnMovementArea = false }, null)));

    [Fact]
    public void TrafficWithARoute_OccupiesTheTaxiway_WhileNothingSaysWhenItMoves()
    {
        RouteTraffic held = Driving("UAL1", Route((40, 1500, 0), (41, 1500, 900)), null);

        AssertOccupied(true, Find(held));
        Assert.Empty(Find(held with { Route = held.Route! with { StartsInSeconds = 0 } }));
    }

    [Fact]
    public void WhetherItIsOnTheMovementArea_IsAskedOnlyOfTrafficThatStands()
    {
        RouteTraffic held = Driving("UAL1", Route((40, 1500, 0), (41, 1500, 900)), null);
        AircraftPicture unknown = held.Aircraft with { OnMovementArea = null };

        Assert.Empty(Find(new RouteTraffic(unknown, held.Route! with { StartsInSeconds = 0 })));
        Assert.Throws<ArgumentException>(() => Find(new RouteTraffic(unknown, held.Route)));
        Assert.Throws<ArgumentException>(() => Find(new RouteTraffic(unknown, null)));
    }

    [Fact]
    public void HeadOn_ComesBeforeANearerJunction()
    {
        RouteTraffic other = Driving("UAL1", Route((5, 1000, 1000), (2, 1000, 0), (50, 3000, 900), (4, 3000, 0), (3, 2000, 0)));

        AssertOne(RouteConflictKind.HeadOn, 2000, Find(other));
    }

    [Fact]
    public void OneAircraft_HeadOnComesBeforeOccupied_AndOccupiedBeforeANearerJunction()
    {
        AircraftPicture other = At("UAL1", 2500, 0);
        var held = new RouteTraffic(other, Route((40, 2500, 0), (41, 2500, 900)));
        var crossing = new RouteTraffic(other, Across() with { StartsInSeconds = 0 });
        var against = new RouteTraffic(other, Route((4, 3000, 0), (3, 2000, 0)) with { StartsInSeconds = 60 });
        FieldRoute longer = Route((1, 0, 0), (2, 1000, 0), (22, 1500, 0), (23, 2400, 0), (3, 2600, 0), (4, 3000, 0));

        AssertOne(RouteConflictKind.Junction, 1000, Find(longer, crossing));
        AssertOne(RouteConflictKind.Occupied, 2400, Find(longer, held, crossing));
        AssertOne(RouteConflictKind.Occupied, 2400, Find(longer, crossing, held));
        AssertOne(RouteConflictKind.HeadOn, 2600, Find(longer, held, against));
        AssertOne(RouteConflictKind.HeadOn, 2600, Find(longer, crossing, held, against));
    }

    [Fact]
    public void OneAircraft_MeetsTheAskerWhereItIsNearestAlongTheRoute_OnEitherOfItsRoutes()
    {
        AircraftPicture other = At("UAL1", 1500, 1000);
        var far = new RouteTraffic(other, Route((5, 1500, 1000), (3, 2000, 0), (6, 2000, -1000)) with { StartsInSeconds = 0 });
        var near = new RouteTraffic(other, Across() with { StartsInSeconds = 0 });

        AssertOne(RouteConflictKind.Junction, 2000, Find(far));
        AssertOne(RouteConflictKind.Junction, 1000, Find(far, near));
        AssertOne(RouteConflictKind.Junction, 1000, Find(near, far));
    }

    /// <summary>The asker's legs run from 0 ft to 1,000 ft, on to 2,000 ft and on to 3,000 ft; places 2 and 3 are where they meet.</summary>
    [Theory]
    [InlineData(1990, 1)]
    [InlineData(2000, 1)]
    [InlineData(2010, 2)]
    public void OccupiedTaxiway_IsAboutTheLegTheTrafficStandsNearest(double eastFt, int leg)
    {
        RouteConflict conflict = Assert.Single(Find(new RouteTraffic(At("UAL1", eastFt, 5), null)));

        Assert.Equal((RouteConflictKind.Occupied, leg), (conflict.Kind, conflict.Leg));
        Assert.Equal(1000.0 * leg, conflict.AlongFt, 1e-9);
    }

    [Fact]
    public void HeadOn_IsAboutTheFirstLegDrivenTheOtherWay()
    {
        RouteTraffic overTwoLegs = Driving("UAL1", Route((4, 3000, 0), (3, 2000, 0), (2, 1000, 0)));
        RouteTraffic overTheLast = Driving("UAL1", Route((4, 3000, 0), (3, 2000, 0), (8, 2000, 900)));

        Assert.Equal((RouteConflictKind.HeadOn, 1), KindAndLeg(Find(overTwoLegs)));
        Assert.Equal((RouteConflictKind.HeadOn, 2), KindAndLeg(Find(overTheLast)));
    }

    [Fact]
    public void Junction_IsAboutTheLegThatEntersThePlace()
    {
        RouteTraffic atPlace3 = Driving("UAL1", Route((5, 2000, 1000), (3, 2000, 0), (6, 2000, -1000)));
        RouteTraffic atTheCorner = Driving("UAL1", Route((5, 1100, 1100), (9, 1100, 0), (6, 1100, -1000)));

        Assert.Equal((RouteConflictKind.Junction, 1), KindAndLeg(Find(atPlace3)));
        Assert.Equal((RouteConflictKind.Junction, 1), KindAndLeg(Find(WithCorner(Candidate, leg: 1), atTheCorner)));
    }

    /// <summary>The second time round comes 2,000 s later, long after the asker has gone.</summary>
    [Fact]
    public void TrafficThatComesByTwice_CountsTheFirstTime()
    {
        FieldRoute legTwice = Route((3, 2000, 0), (2, 1000, 0), (40, 1000, 20000), (3, 2000, 0), (2, 1000, 0));
        FieldRoute placeTwice = Route((5, 1000, 1000), (2, 1000, 0), (60, 1000, -20000), (2, 1000, 0));

        AssertOne(RouteConflictKind.HeadOn, 1000, Find(Driving("UAL1", legTwice)));
        AssertOne(RouteConflictKind.Junction, 1000, Find(Driving("UAL1", placeTwice)));
    }

    [Fact]
    public void TaxiSeconds_IsTheWholeWayAtTheTaxiSpeed_FromWhereTheAircraftIs()
    {
        Assert.Equal(150, RouteConflicts.TaxiSeconds(Asker, Candidate), 1e-9);
        Assert.Equal(125, RouteConflicts.TaxiSeconds(Asker with { Position = new FieldPoint(500, 0) }, Candidate), 1e-9);
        Assert.Equal(110, RouteConflicts.TaxiSeconds(Asker, Candidate with { LegLeftFt = 200 }), 1e-9);
    }

    [Fact]
    public void Traffic_IsWhatDrivesOrStandsOnTheField()
    {
        AircraftPicture driving = At("AAL1", 1500, 0) with { Route = Across() };
        AircraftPicture done = At("AAL2", 1500, 0) with { Route = Across() with { LegsDriven = 2 } };
        AircraftPicture standing = At("AAL3", 1500, 0);

        Assert.Equal(
            [new RouteTraffic(driving, driving.Route), new RouteTraffic(done, null), new RouteTraffic(standing, null)],
            TrafficOf(
                driving,
                done,
                standing,
                standing with
                {
                    Id = "BAW1",
                    FieldId = "SFO",
                },
                standing with
                {
                    Id = "BAW2",
                    Position = null,
                    Facing = null,
                },
                standing with
                {
                    Id = "BAW3",
                    UsingRunway = true,
                },
                standing with
                {
                    Id = "BAW4",
                    Place = new Place(PlaceKind.Stand, null),
                }
            )
        );
    }

    [Theory]
    [InlineData(995, 5)]
    [InlineData(900, 0)]
    public void IssuedRoute_InFlight_StartsAfterTheReaction(double issuedAt, double startsIn)
    {
        AircraftPicture parked = Parked("UAL1");

        RouteTraffic entry = Assert.Single(TrafficOf(new IssuedRoute(Across(), issuedAt, InFlight: true, WaitsFor: null), parked));

        Assert.Equal(Across().Legs.Select(leg => leg.To), entry.Route!.Legs.Select(leg => leg.To));
        Assert.Equal(startsIn, entry.Route.StartsInSeconds);
    }

    [Fact]
    public void IssuedRoute_Reported_CountsOnlyWhileATaxiOfTheAisIsDeferred()
    {
        var issued = new IssuedRoute(Across(), 995, InFlight: false, WaitsFor: null);
        AircraftPicture parked = Parked("UAL1");
        var taxi = new PendingOrder(OrderKind.Taxi, null, FromAi: true);

        Assert.Empty(TrafficOf(issued, parked));
        Assert.Empty(TrafficOf(issued, parked with { Told = [taxi with { FromAi = false }, taxi with { Kind = OrderKind.Other }] }));
        Assert.Equal(5, Assert.Single(TrafficOf(issued, parked with { Told = [taxi] })).Route!.StartsInSeconds);
    }

    [Fact]
    public void IssuedRoute_ThatGivesWay_HasNoStart()
    {
        var issued = new IssuedRoute(Across(), 995, InFlight: false, WaitsFor: null);
        var givesWay = new PendingOrder(OrderKind.Taxi, "DAL9", FromAi: true);
        var free = new PendingOrder(OrderKind.Taxi, null, FromAi: true);

        Assert.Null(Assert.Single(TrafficOf(issued, Parked("UAL1") with { Told = [givesWay, free] })).Route!.StartsInSeconds);
        Assert.Equal(5, Assert.Single(TrafficOf(issued, Parked("UAL1") with { Told = [free, givesWay] })).Route!.StartsInSeconds);
    }

    /// <summary>The asker is at the place both pass after 50 s; the other aircraft is after 50 s from 1,000 ft and 150 s from 3,000 ft.</summary>
    [Theory]
    [InlineData(3000, 1000, true)]
    [InlineData(1000, 3000, false)]
    public void IssuedRoute_IsMeasuredFromWhereTheAircraftIsNow(double leftWhenIssuedFt, double leftNowFt, bool isConflict)
    {
        FieldRoute stored = WithCorner(Across(), leg: 0) with { LegLeftFt = leftWhenIssuedFt, CornerLeftFt = leftWhenIssuedFt };

        IReadOnlyList<RouteTraffic> traffic = TrafficOf(new IssuedRoute(stored, 900, InFlight: true, WaitsFor: null), At("UAL1", 1000, leftNowFt));

        Assert.Equal(isConflict, Find([.. traffic]).Count == 1);
    }

    [Fact]
    public void IssuedRoute_FollowsTheDrivenOne()
    {
        AircraftPicture driving = At("UAL1", 1500, 0) with { Route = Candidate with { StartsInSeconds = 0 } };

        IReadOnlyList<RouteTraffic> traffic = TrafficOf(new IssuedRoute(Across(), 995, InFlight: true, WaitsFor: null), driving);

        Assert.Equal([0.0, 5.0], traffic.Select(entry => entry.Route!.StartsInSeconds));
        Assert.Same(Candidate.Legs, traffic[0].Route!.Legs);
    }

    [Fact]
    public void TrafficToldToWaitForTheAsker_StandsWhereItIs()
    {
        AircraftPicture driving = At("UAL1", 1500, 0) with { Route = Across() };
        AircraftPicture holds = driving with { HeldUpBy = [new HeldUp(Asker.Id, HoldCause.ToldToGiveWay)] };
        AircraftPicture deferred = driving with { Told = [new PendingOrder(OrderKind.Other, Asker.Id, FromAi: false)] };
        AircraftPicture yields = driving with { HeldUpBy = [new HeldUp(Asker.Id, HoldCause.Yields)] };
        AircraftPicture forAnother = driving with { HeldUpBy = [new HeldUp("DAL9", HoldCause.ToldToGiveWay)] };

        Assert.Null(Assert.Single(TrafficOf(holds)).Route);
        Assert.Null(Assert.Single(TrafficOf(deferred)).Route);
        Assert.NotNull(Assert.Single(TrafficOf(yields)).Route);
        Assert.NotNull(Assert.Single(TrafficOf(forAnother)).Route);
        Assert.Empty(TrafficOf(holds with { Place = new Place(PlaceKind.Stand, null) }));
    }

    [Fact]
    public void Conflicts_AreTheSame_WhateverOrderTheTrafficIsListedIn()
    {
        AircraftPicture[] others =
        [
            At("DAL3", 1500, 0),
            At("AAL2", 1400, 0),
            At("UAL1", 1000, 1000) with
            {
                Route = Across() with { StartsInSeconds = 0 },
            },
            At("BAW4", 3000, 0) with
            {
                Route = Route((4, 3000, 0), (3, 2000, 0)) with { StartsInSeconds = 0 },
            },
        ];
        string[] expected = ["AAL2 Occupied 1000", "DAL3 Occupied 1000", "UAL1 Junction 1000", "BAW4 HeadOn 2000"];

        foreach (AircraftPicture[] order in Orders(others))
        {
            IReadOnlyList<RouteTraffic> listed = [.. order.Select(other => new RouteTraffic(other, other.Route))];

            Assert.Equal(expected, Find([.. listed]).Select(Text));
            Assert.Equal(expected, Find([.. TrafficOf(order)]).Select(Text));
        }

        static string Text(RouteConflict conflict) => $"{conflict.AircraftId} {conflict.Kind} {conflict.AlongFt}";
    }

    private static IEnumerable<AircraftPicture[]> Orders(AircraftPicture[] aircraft) =>
        (aircraft.Length < 2)
            ? [aircraft]
            : aircraft.SelectMany(first => Orders([.. aircraft.Where(other => other != first)]).Select(rest => (AircraftPicture[])[first, .. rest]));

    private static IReadOnlyList<RouteConflict> Find(params RouteTraffic[] traffic) => Find(Candidate, traffic);

    private static IReadOnlyList<RouteConflict> Find(FieldRoute candidate, params RouteTraffic[] traffic) =>
        RouteConflicts.Find(Asker, candidate, traffic, 0);

    private static IReadOnlyList<RouteTraffic> TrafficOf(params AircraftPicture[] others) => TrafficOf(null, others);

    /// <summary>The traffic of a picture with the asker in it, sorted as a picture is; the issued route is every other aircraft's.</summary>
    private static IReadOnlyList<RouteTraffic> TrafficOf(IssuedRoute? issued, params AircraftPicture[] others)
    {
        TrafficPicture picture = Pictures.Traffic(Now, [], [.. others.Append(Asker).OrderBy(aircraft => aircraft.Id, StringComparer.Ordinal)]) with
        {
            ReactionSeconds = 10,
            Fields = [new FieldPicture("OAK", null), new FieldPicture("SFO", null)],
        };
        PictureCheck.Check(picture);
        return RouteConflicts.TrafficFor(picture, Asker, _ => issued);
    }

    private static (RouteConflictKind Kind, int Leg) KindAndLeg(IReadOnlyList<RouteConflict> found)
    {
        RouteConflict conflict = Assert.Single(found);
        return (conflict.Kind, conflict.Leg);
    }

    private static void AssertOne(RouteConflictKind kind, double alongFt, IReadOnlyList<RouteConflict> found)
    {
        RouteConflict conflict = Assert.Single(found);
        Assert.Equal((kind, "UAL1"), (conflict.Kind, conflict.AircraftId));
        Assert.Equal(alongFt, conflict.AlongFt, 1e-9);
    }

    private static void AssertOccupied(bool isConflict, IReadOnlyList<RouteConflict> found)
    {
        if (isConflict)
        {
            AssertOne(RouteConflictKind.Occupied, 1000, found);
        }
        else
        {
            Assert.Empty(found);
        }
    }

    /// <summary>From the north over place 2, where it is after 50 s, and on to the south.</summary>
    private static FieldRoute Across() => Route((5, 1000, 1000), (2, 1000, 0), (6, 1000, -1000));

    private static RouteTraffic Driving(string id, FieldRoute route, double? startsInSeconds = 0)
    {
        FieldPoint start = route.Legs[route.LegsDriven].Shape[0];
        FieldRoute timed = route with { StartsInSeconds = startsInSeconds };
        return new RouteTraffic(At(id, start.EastFt, start.NorthFt) with { Route = timed }, timed);
    }

    /// <summary>An aircraft standing on the movement area, facing west: against the asker's route.</summary>
    internal static AircraftPicture At(string id, double eastFt, double northFt)
    {
        AircraftPicture aircraft = Pictures.Aircraft(id);
        return aircraft with
        {
            Kind = aircraft.Kind with { LengthFt = 100, WingspanFt = 100, TaxiSpeedKts = FeetPerSecond / 1.68781 },
            FieldId = Field,
            Place = new Place(PlaceKind.HoldingInPosition, null),
            Position = new FieldPoint(eastFt, northFt),
            Facing = West,
            OnMovementArea = true,
        };
    }

    private static AircraftPicture Parked(string id) => At(id, 1000, 1000) with { Place = new Place(PlaceKind.Stand, null) };

    private static AircraftPicture Long(AircraftPicture aircraft) => aircraft with { Kind = aircraft.Kind with { LengthFt = 800 } };

    /// <summary>A route of straight legs through these places.</summary>
    internal static FieldRoute Route(params (int Node, double EastFt, double NorthFt)[] places)
    {
        var legs = new List<RouteLeg>();
        double endFt = 0;
        for (int i = 1; i < places.Length; i++)
        {
            var from = new FieldPoint(places[i - 1].EastFt, places[i - 1].NorthFt);
            var to = new FieldPoint(places[i].EastFt, places[i].NorthFt);
            double lengthFt = FieldMath.DistanceFt(from, to);
            endFt += lengthFt;
            legs.Add(
                new RouteLeg(places[i].Node, endFt)
                {
                    From = places[i - 1].Node,
                    LengthFt = lengthFt,
                    Shape = [from, to],
                }
            );
        }

        return new FieldRoute(legs, [], 0, 0);
    }

    /// <summary>The route with that leg cutting the corner at place 9, 100 ft from the leg's start.</summary>
    private static FieldRoute WithCorner(FieldRoute route, int leg) =>
        route with
        {
            Legs = [.. route.Legs.Select((each, i) => (i == leg) ? each with { CornerNode = 9, CornerFt = 100 } : each)],
        };
}
