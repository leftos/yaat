using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Waits;

namespace Yaat.ControllerAi.Tests;

/// <summary>Who a held push's reservation holds, which routes enter its alley, and which of several is taken.</summary>
public class ReservationTests
{
    private const string Holder = "ASA100";
    private const string Asker = "SWA200";
    private const string Blocker = "UAL300";
    private const int AlleyNode = 10;
    private const int Outside = 99;

    [Theory]
    [InlineData(Holder, PlaceKind.HoldingInPosition, Outside, false)]
    [InlineData(Asker, PlaceKind.Stand, AlleyNode, true)]
    [InlineData(Asker, PlaceKind.HoldingInPosition, AlleyNode, false)]
    [InlineData(Asker, PlaceKind.Taxiing, AlleyNode, false)]
    [InlineData(Asker, PlaceKind.HoldingInPosition, Outside, true)]
    public void CanHold_ByWhoAsksAndWhereItStands(string id, PlaceKind place, int node, bool held) =>
        Assert.Equal(held, CanHold(Aircraft(id, place, node), [], []));

    [Theory]
    [InlineData(AlleyNode, false)]
    [InlineData(Outside, true)]
    public void CanHold_AnAskerThatYieldsToTheHolder_ByWhetherItStandsInTheAlley(int node, bool held) =>
        Assert.Equal(held, CanHold(Aircraft(Asker, PlaceKind.Taxiing, node), [], new() { [Asker] = [Holder] }));

    [Theory]
    [InlineData(PlaceKind.Stand, AlleyNode, true)]
    [InlineData(PlaceKind.Other, Outside, true)]
    public void CanHold_AnAskerToldToWaitForTheHolder_IsStillHeld(PlaceKind place, int node, bool held)
    {
        AircraftPicture asker = Aircraft(Asker, place, node) with { Told = [new PendingOrder(OrderKind.Taxi, Holder, FromAi: true)] };

        Assert.Equal(held, CanHold(asker, [], []));
    }

    [Fact]
    public void CanHold_AnAskerThePushWaitsOn_IsNotHeld() => Assert.False(CanHold(Aircraft(Asker, PlaceKind.Stand, Outside), [Asker], []));

    [Fact]
    public void CanHold_AnAskerReachedThroughAWaitOrAYield_IsNotHeld()
    {
        var waits = new WaitGraph();
        waits.Set("push", Blocker, Asker);
        AircraftPicture asker = Aircraft(Asker, PlaceKind.Stand, Outside);

        Assert.False(Reserving([Blocker]).CanHold(asker, waits, _ => []));
        Assert.False(CanHold(asker, [Blocker], new() { [Blocker] = [Asker] }));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void TakenBy_AnAircraftThatHasToLeaveTheRunway_IsNeverHeld(bool tailInside, bool stoppedOnExit)
    {
        AircraftPicture asker = Aircraft(Asker, PlaceKind.HoldingInPosition, Outside) with
        {
            TailInsideRunway = tailInside,
            StoppedOnRunwayExit = stoppedOnExit,
        };

        Assert.Null(TakenBy(asker, [Reserving([])], Route(AlleyNode)));
    }

    [Fact]
    public void TakenBy_TakesTheFirstReservationInTheOrderGiven()
    {
        Reservation first = Reserving([]);
        Reservation second = Reserving([]) with { HolderId = Blocker };
        AircraftPicture asker = Aircraft(Asker, PlaceKind.Stand, Outside);

        Assert.Same(first, TakenBy(asker, [first, second], Route(AlleyNode)));
        Assert.Same(second, TakenBy(asker, [second, first], Route(AlleyNode)));
    }

    [Theory]
    [InlineData(true, new[] { Outside, AlleyNode, 98 })]
    [InlineData(false, new[] { Outside, 98 })]
    [InlineData(false, new int[0])]
    public void TakenBy_ByWhereTheRouteGoes(bool held, int[] nodes)
    {
        Reservation reservation = Reserving([]);

        Reservation? taken = TakenBy(Aircraft(Asker, PlaceKind.Stand, Outside), [reservation], Route(nodes));

        Assert.Equal(held ? reservation : null, taken);
    }

    [Fact]
    public void TakenBy_AReservationAtAnotherField_OrThatCannotHold_NeverAsksForTheRoute()
    {
        var reservations = new Reservations();
        reservations.Add(Reserving([]) with { FieldId = "SFO" });
        reservations.Add(Reserving([Asker]));

        Assert.Null(
            reservations.TakenBy(
                Aircraft(Asker, PlaceKind.Stand, Outside),
                new WaitGraph(),
                _ => [],
                () => throw new InvalidOperationException("no route is needed")
            )
        );
    }

    [Fact]
    public void TakenBy_WithNoRouteFound_HoldsNothing() => Assert.Null(TakenBy(Aircraft(Asker, PlaceKind.Stand, Outside), [Reserving([])], null));

    [Theory]
    [InlineData(599, true)]
    [InlineData(601, false)]
    public void NoAlley_TheRadiusRoundTheStandIsTheAlley(double feet, bool inside)
    {
        Reservation reservation = Reserving([]) with { Alley = null };
        var point = new FieldPoint(feet, 0);
        AircraftPicture standing = Aircraft(Asker, PlaceKind.Taxiing, Outside) with { NearestNode = new(new MapNode(Outside, point)) };

        Assert.Equal(inside, reservation.EntersAlley([new RouteLeg(Outside, feet) { Shape = [new FieldPoint(5000, 0), point] }]));
        Assert.Equal(!inside, reservation.CanHold(standing, new WaitGraph(), _ => []));
    }

    private static Reservation Reserving(string[] waitsOn) =>
        new(Holder, "8", new FieldPoint(0, 0), "OAK")
        {
            Alley = new HashSet<int> { AlleyNode },
            RadiusFt = 600,
            WaitsOn = waitsOn.ToHashSet(StringComparer.Ordinal),
        };

    private static AircraftPicture Aircraft(string id, PlaceKind place, int node) =>
        Pictures.Aircraft(id) with
        {
            FieldId = "OAK",
            Place = new Place(place, null),
            NearestNode = new(new MapNode(node, new FieldPoint(0, 0))),
        };

    private static FieldRoute Route(params int[] nodes) => new([.. nodes.Select((node, leg) => new RouteLeg(node, leg + 1))], [], 0, 0);

    private static bool CanHold(AircraftPicture asker, string[] waitsOn, Dictionary<string, string[]> yields) =>
        Reserving(waitsOn).CanHold(asker, new WaitGraph(), id => yields.GetValueOrDefault(id, []));

    private static Reservation? TakenBy(AircraftPicture asker, Reservation[] held, FieldRoute? route)
    {
        var reservations = new Reservations();
        foreach (Reservation reservation in held)
        {
            reservations.Add(reservation);
        }

        return reservations.TakenBy(asker, new WaitGraph(), _ => [], () => route);
    }
}
