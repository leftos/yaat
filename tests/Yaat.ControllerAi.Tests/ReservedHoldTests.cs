using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Waits;

namespace Yaat.ControllerAi.Tests;

/// <summary>When a held push's reservation holds a taxi request, what the crew is told, and which wait is left behind.</summary>
public class ReservedHoldTests
{
    private const string Rule = "answer-taxi-out";
    private const string Holder = "ASA100";
    private const string OtherHolder = "UAL300";
    private const string Asker = "SWA200";
    private const int AlleyNode = 10;
    private const int Outside = 99;

    private static readonly FieldRoute IntoTheAlley = new([new RouteLeg(Outside, 100), new RouteLeg(AlleyNode, 200)], [], 0, 0);
    private static readonly FieldRoute Elsewhere = new([new RouteLeg(Outside, 100)], [], 0, 0);

    private readonly WaitGraph _waits = new();

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeldAndUnanswered_GetsTheStandby_AndWaitsOnTheHolder(bool canTransmit)
    {
        HeldRequest? held = ReservedHold.Judge(Question(Asking(answered: false), Reserving(Holder)), canTransmit, () => IntoTheAlley);

        Assert.Equal(Holder, held?.By.HolderId);
        StandbyAnswer standby = Assert.IsType<StandbyAnswer>(held?.Standby);
        Assert.Equal((StandbyCause.PushingAhead, "8"), (standby.Instruction.Cause, standby.Instruction.Stand));
        Assert.Equal([Holder], standby.Instruction.Traffic);
        Assert.Equal(Rule, standby.Why.Rule);
        Assert.Equal([Holder], _waits.WaitsOf(Asker));
    }

    [Fact]
    public void HeldAndAnswered_WaitsOnTheHolder_AndIsToldNothing()
    {
        HeldRequest? held = ReservedHold.Judge(Question(Asking(answered: true), Reserving(Holder)), canTransmit: true, () => IntoTheAlley);

        Assert.Equal(Holder, held?.By.HolderId);
        Assert.Null(held?.Standby);
        Assert.Equal([Holder], _waits.WaitsOf(Asker));
    }

    [Fact]
    public void AnsweredWhileThePositionCannotTransmit_IsNotJudged_AndItsWaitStays()
    {
        _waits.Set(Rule, Asker, OtherHolder);

        Assert.Null(ReservedHold.Judge(Question(Asking(answered: true), Reserving(Holder)), canTransmit: false, NoRouteIsNeeded));

        Assert.Equal([OtherHolder], _waits.WaitsOf(Asker));
    }

    [Fact]
    public void NoReservation_AsksForNoRoute_AndClearsTheWait()
    {
        _waits.Set(Rule, Asker, Holder);

        Assert.Null(ReservedHold.Judge(Question(Asking(answered: false)), canTransmit: true, NoRouteIsNeeded));

        Assert.Empty(_waits.WaitsOf(Asker));
    }

    [Theory]
    [InlineData(Rule, false)]
    [InlineData("push-off-stand", true)]
    public void RouteClearOfTheAlley_IsNotHeld_AndOnlyTheRulesOwnWaitIsCleared(string owner, bool stays)
    {
        _waits.Set(owner, Asker, Holder);

        Assert.Null(ReservedHold.Judge(Question(Asking(answered: false), Reserving(Holder)), canTransmit: true, () => Elsewhere));

        Assert.Equal(stays, _waits.WaitsOf(Asker).Any());
    }

    [Fact]
    public void ArrivalOnItsRunwayExit_IsNeverHeld()
    {
        AircraftPicture arrival = Asking(answered: false) with { StoppedOnRunwayExit = true };

        Assert.Null(ReservedHold.Judge(Question(arrival, Reserving(Holder)), canTransmit: true, () => IntoTheAlley));

        Assert.Empty(_waits.WaitsOf(Asker));
    }

    [Theory]
    [InlineData(Holder, OtherHolder)]
    [InlineData(OtherHolder, Holder)]
    public void TwoReservationsOfOneAlley_TheFirstMadeHolds(string first, string second)
    {
        HoldQuestion question = Question(Asking(answered: false), Reserving(first), Reserving(second));

        Assert.Equal(first, ReservedHold.Judge(question, canTransmit: true, () => IntoTheAlley)?.By.HolderId);

        Assert.Equal([first], _waits.WaitsOf(Asker));
    }

    private static FieldRoute? NoRouteIsNeeded() => throw new InvalidOperationException("no route is needed");

    private static AircraftPicture Asking(bool answered) =>
        Pictures.Aircraft(Asker) with
        {
            FieldId = "OAK",
            Place = new Place(PlaceKind.Stand, null),
            Ask = new PilotAsk(AskKind.TaxiOut) { Answered = answered },
        };

    private static Reservation Reserving(string holder) =>
        new(holder, "8", new FieldPoint(0, 0), "OAK")
        {
            Alley = new HashSet<int> { AlleyNode },
            RadiusFt = 600,
            WaitsOn = new HashSet<string>(StringComparer.Ordinal),
        };

    private HoldQuestion Question(AircraftPicture asker, params Reservation[] held)
    {
        var reservations = new Reservations();
        foreach (Reservation reservation in held)
        {
            reservations.Add(reservation);
        }

        return new HoldQuestion
        {
            Asker = asker,
            Rule = Rule,
            Reservations = reservations,
            Waits = _waits,
            YieldsOf = _ => [],
        };
    }
}
