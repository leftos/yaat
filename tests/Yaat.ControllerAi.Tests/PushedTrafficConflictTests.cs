using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Routes;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// An aircraft a tug pushes, or has left, on a route's pavement with no taxi yet is in the way of a taxi over that pavement: it needs
/// its own taxi before it moves, and turns about for it, so neither the way it faces nor the ramp under it makes it a queue.
/// </summary>
public class PushedTrafficConflictTests
{
    private const string AskerId = "SWA1";
    private const string OtherId = "UAL1";

    /// <summary>Half of both spans and 25 ft: the room two aircraft 100 ft wide need between them.</summary>
    private const double WingtipRoomFt = 125;

    [Theory]
    [InlineData(PlaceKind.HoldingAfterPush, 1, true)] // faces the route's way, on the movement area: S1 at KOAK
    [InlineData(PlaceKind.HoldingAfterPush, -1, false)] // faces against the route, on the ramp: TE at KOAK
    [InlineData(PlaceKind.HoldingAfterPush, 1, false)]
    [InlineData(PlaceKind.HoldingAfterPush, -1, true)]
    [InlineData(PlaceKind.Pushing, 1, true)]
    [InlineData(PlaceKind.Pushing, -1, false)]
    [InlineData(PlaceKind.Pushing, 1, false)]
    [InlineData(PlaceKind.Pushing, -1, true)]
    public void PushedAircraft_OccupiesTheRoute_WhicheverWayItFacesAndWhereverItStands(PlaceKind kind, double facingEast, bool onMovementArea)
    {
        AircraftPicture pushed = At(kind, 1500, 0) with { Facing = new FieldDirection(facingEast, 0), OnMovementArea = onMovementArea };

        AssertOccupied(1, Find(pushed));
    }

    /// <summary>Only a pushed aircraft is in the way as it stands; any other is a queue facing the route's way, and none on the ramp.</summary>
    [Theory]
    [InlineData(PlaceKind.Taxiing)]
    [InlineData(PlaceKind.Following)]
    [InlineData(PlaceKind.HoldingInPosition)]
    [InlineData(PlaceKind.HoldingShort)]
    public void AircraftNotPushed_OccupiesTheRoute_OnlyFacingAgainstItOnTheMovementArea(PlaceKind kind)
    {
        AircraftPicture against = At(kind, 1500, 0);

        AssertOccupied(1, Find(against));
        Assert.Empty(Find(against with { Facing = new FieldDirection(1, 0) }));
        Assert.Empty(Find(against with { OnMovementArea = false }));
    }

    [Theory]
    [InlineData(PlaceKind.HoldingAfterPush, WingtipRoomFt - 0.1, true)]
    [InlineData(PlaceKind.HoldingAfterPush, WingtipRoomFt, false)]
    [InlineData(PlaceKind.Pushing, WingtipRoomFt - 0.1, true)]
    [InlineData(PlaceKind.Pushing, WingtipRoomFt, false)]
    public void PushedAircraft_OccupiesTheRoute_OnlyWithinItsWingtips(PlaceKind kind, double asideFt, bool isConflict)
    {
        IReadOnlyList<RouteConflict> found = Find(At(kind, 1500, asideFt));

        if (isConflict)
        {
            AssertOccupied(1, found);
            return;
        }

        Assert.Empty(found);
    }

    /// <summary>The asker sets out east from the origin: what is west of it is behind it, what is square north of it is not.</summary>
    [Theory]
    [InlineData(PlaceKind.HoldingAfterPush, -100, 0, false)]
    [InlineData(PlaceKind.HoldingAfterPush, -1, 90, false)]
    [InlineData(PlaceKind.HoldingAfterPush, 0, 90, true)]
    [InlineData(PlaceKind.HoldingAfterPush, 1, 90, true)]
    [InlineData(PlaceKind.Pushing, -100, 0, false)]
    [InlineData(PlaceKind.Pushing, 0, 90, true)]
    public void PushedAircraftBehindWhereTheAskerSetsOut_IsNotInTheWay(PlaceKind kind, double eastFt, double northFt, bool isConflict)
    {
        IReadOnlyList<RouteConflict> found = Find(At(kind, eastFt, northFt));

        if (isConflict)
        {
            AssertOccupied(0, found);
            return;
        }

        Assert.Empty(found);
    }

    /// <summary>The route starts 300 ft east of the asker: what stands on the way there is ahead of it, however far from that start.</summary>
    [Theory]
    [InlineData(PlaceKind.HoldingAfterPush, -150, 0, true)]
    [InlineData(PlaceKind.Pushing, -150, 0, true)]
    [InlineData(PlaceKind.HoldingAfterPush, -150, WingtipRoomFt - 0.1, true)]
    [InlineData(PlaceKind.HoldingAfterPush, -150, WingtipRoomFt, false)]
    [InlineData(PlaceKind.HoldingAfterPush, -310, 0, false)]
    public void PushedAircraftBetweenTheAskerAndTheStartOfItsRoute_IsInTheWay(PlaceKind kind, double eastFt, double northFt, bool isConflict)
    {
        IReadOnlyList<RouteConflict> found = FindFrom(-300, At(kind, eastFt, northFt));

        if (isConflict)
        {
            AssertOccupied(0, found);
            Assert.Equal(0, found[0].AlongFt);
            return;
        }

        Assert.Empty(found);
    }

    /// <summary>
    /// The route runs 60 ft north and turns west: what stands behind its start is out of the way of the first leg alone, and still within
    /// its wingtips of the second.
    /// </summary>
    [Theory]
    [InlineData(PlaceKind.HoldingAfterPush, -40, true)]
    [InlineData(PlaceKind.Pushing, -40, true)]
    [InlineData(PlaceKind.HoldingAfterPush, -70, false)]
    public void PushedAircraftBehindWhereTheAskerSetsOut_IsStillInTheWayOfALaterLeg(PlaceKind kind, double northFt, bool isConflict)
    {
        FieldRoute turnsBack = RouteConflictTests.Route((1, 0, 0), (2, 0, 60), (3, -1000, 60));

        IReadOnlyList<RouteConflict> found = FindOn(turnsBack, At(kind, -88, northFt));

        if (isConflict)
        {
            AssertOccupied(1, found);
            return;
        }

        Assert.Empty(found);
    }

    [Fact]
    public void PushedAircraft_OnARouteOfOneLeg_IsInTheWayOnlyFromTheStartOn()
    {
        FieldRoute oneLeg = RouteConflictTests.Route((1, 0, 0), (2, 1000, 0));

        Assert.Empty(FindOn(oneLeg, At(PlaceKind.HoldingAfterPush, -100, 0)));
        AssertOccupied(0, FindOn(oneLeg, At(PlaceKind.HoldingAfterPush, 100, 90)));
    }

    /// <summary>The asker stands at the start of a route with short leading legs: what is behind it is behind each of them.</summary>
    [Theory]
    [InlineData(new double[] { 110, 120, 1000 })]
    [InlineData(new double[] { 110, 120, 130, 1000 })]
    public void PushedAircraftBehindEachShortLeadingLeg_IsNotInTheWay(double[] nodesEastFt)
    {
        FieldRoute shortLegs = RouteConflictTests.Route([.. nodesEastFt.Select((eastFt, i) => (i + 1, eastFt, 0.0))]);

        IReadOnlyList<RouteConflict> found = RouteConflicts.Find(
            RouteConflictTests.At(AskerId, 110, 0),
            shortLegs,
            [new RouteTraffic(At(PlaceKind.HoldingAfterPush, 0, 0), null)],
            0
        );

        Assert.Empty(found);
    }

    [Fact]
    public void PushedAircraftAheadOnTheSecondLeg_IsInTheWayOfThatLeg()
    {
        FieldRoute shortFirstLeg = RouteConflictTests.Route((1, 0, 0), (2, 10, 0), (3, 1000, 0));

        AssertOccupied(1, FindOn(shortFirstLeg, At(PlaceKind.HoldingAfterPush, 60, 0)));
    }

    /// <summary>The asker stands about 10 ft from the start of its route, so there is no way to that start: the leg alone decides.</summary>
    [Theory]
    [InlineData(-100, false)]
    [InlineData(50, true)]
    public void PushedAircraftBesideAnAskerAtItsStart_IsJudgedByTheLegsAlone(double eastFt, bool isConflict)
    {
        FieldRoute justAhead = RouteConflictTests.Route((1, 2, 10), (2, 1000, 10));

        IReadOnlyList<RouteConflict> found = FindOn(justAhead, At(PlaceKind.HoldingAfterPush, eastFt, 30));

        if (isConflict)
        {
            AssertOccupied(0, found);
            return;
        }

        Assert.Empty(found);
    }

    /// <summary>The start is ahead of the asker, and the pushed aircraft is beside the way to it, behind the start itself.</summary>
    [Theory]
    [InlineData(14, false)]
    [InlineData(16, true)]
    public void PushedAircraftBesideTheWayToTheStart_CountsOnlyWhenTheAskerIsNotAtThatStart(double shortOfStartFt, bool isConflict)
    {
        IReadOnlyList<RouteConflict> found = FindFrom(-shortOfStartFt, At(PlaceKind.HoldingAfterPush, -8, 100));

        if (isConflict)
        {
            AssertOccupied(0, found);
            return;
        }

        Assert.Empty(found);
    }

    [Fact]
    public void PushedAircraftBehindAnAskerAFewFeetPastTheStart_IsNotInTheWay() => Assert.Empty(FindFrom(5, At(PlaceKind.HoldingAfterPush, -100, 0)));

    [Fact]
    public void AircraftNotPushed_BehindWhereTheAskerSetsOut_IsJudgedByTheWayItFaces() =>
        AssertOccupied(0, Find(At(PlaceKind.HoldingInPosition, -100, 0)));

    [Fact]
    public void TwoPushedAircraftInLine_TheOneBehindIsNotInTheWayOfTheOneInFront()
    {
        AircraftPicture behind = At(PlaceKind.HoldingAfterPush, 0, 0) with { Id = AskerId };
        AircraftPicture inFront = At(PlaceKind.HoldingAfterPush, 110, 0);
        FieldRoute fromBehind = RouteConflictTests.Route((1, 0, 0), (2, 1000, 0));
        FieldRoute fromInFront = RouteConflictTests.Route((3, 110, 0), (2, 1000, 0));

        Assert.Empty(RouteConflicts.Find(inFront, fromInFront, [new RouteTraffic(behind, null)], 0));
        AssertOccupied(0, RouteConflicts.Find(behind, fromBehind, [new RouteTraffic(inFront, null)], 0));
    }

    [Theory]
    [InlineData(PlaceKind.HoldingAfterPush)]
    [InlineData(PlaceKind.Pushing)]
    public void PushedAircraftThatWaitsForTheAsker_IsNotInTheWay(PlaceKind kind)
    {
        AircraftPicture pushed = At(kind, 1500, 0);

        Assert.Empty(Find(pushed with { HeldUpBy = [new HeldUp(AskerId, HoldCause.Yields)] }));
        Assert.Empty(Find(pushed with { HeldUpBy = [new HeldUp(AskerId, HoldCause.ToldToGiveWay)] }));
        Assert.Empty(Find(pushed with { Told = [new PendingOrder(OrderKind.Other, AskerId, FromAi: false)] }));
        AssertOccupied(1, Find(pushed with { Told = [new PendingOrder(OrderKind.Other, AskerId, FromAi: false)], Rolling = true }));
        AssertOccupied(1, Find(pushed with { HeldUpBy = [new HeldUp("DAL9", HoldCause.Yields)] }));
        AssertOccupied(1, Find(pushed with { Told = [new PendingOrder(OrderKind.Other, "DAL9", FromAi: false)] }));
    }

    [Fact]
    public void AircraftNotPushedThatYieldsToTheAsker_IsStillInTheWay() =>
        AssertOccupied(1, Find(At(PlaceKind.HoldingInPosition, 1500, 0) with { HeldUpBy = [new HeldUp(AskerId, HoldCause.Yields)] }));

    /// <summary>One whose taxi says when it starts is judged by that taxi: here off to the north, long before the asker comes.</summary>
    [Fact]
    public void AircraftHoldingAfterItsPush_WithATaxi_IsInTheWayOnlyWhileNothingSaysWhenItStarts()
    {
        AircraftPicture pushed = At(PlaceKind.HoldingAfterPush, 1500, 0);
        FieldRoute away = RouteConflictTests.Route((40, 1500, 0), (41, 1500, 900));

        Assert.Empty(Find(new RouteTraffic(pushed, away with { StartsInSeconds = 0 })));
        AssertOccupied(1, Find(new RouteTraffic(pushed, away)));
    }

    private static AircraftPicture At(PlaceKind kind, double eastFt, double northFt) =>
        RouteConflictTests.At(OtherId, eastFt, northFt) with
        {
            Place = new Place(kind, null),
        };

    private static IReadOnlyList<RouteConflict> Find(AircraftPicture other) => Find(new RouteTraffic(other, null));

    private static IReadOnlyList<RouteConflict> Find(RouteTraffic other) => FindFrom(0, other);

    private static IReadOnlyList<RouteConflict> FindFrom(double askerEastFt, AircraftPicture other) =>
        FindFrom(askerEastFt, new RouteTraffic(other, null));

    /// <summary>What an asker on the axis meets on a route that runs east from the origin, over legs of 1,000 ft.</summary>
    private static IReadOnlyList<RouteConflict> FindFrom(double askerEastFt, RouteTraffic other) =>
        RouteConflicts.Find(
            RouteConflictTests.At(AskerId, askerEastFt, 0),
            RouteConflictTests.Route((1, 0, 0), (2, 1000, 0), (3, 2000, 0), (4, 3000, 0)),
            [other],
            0
        );

    private static IReadOnlyList<RouteConflict> FindOn(FieldRoute route, AircraftPicture other) =>
        RouteConflicts.Find(RouteConflictTests.At(AskerId, 0, 0), route, [new RouteTraffic(other, null)], 0);

    private static void AssertOccupied(int leg, IReadOnlyList<RouteConflict> found)
    {
        RouteConflict conflict = Assert.Single(found);
        Assert.Equal((OtherId, RouteConflictKind.Occupied, leg), (conflict.AircraftId, conflict.Kind, conflict.Leg));
    }
}
