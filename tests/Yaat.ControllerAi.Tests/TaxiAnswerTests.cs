using Xunit;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Services;
using Yaat.ControllerAi.Waits;
using static Yaat.ControllerAi.Tests.RouteConflictTests;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// What a taxi request is answered with on one tick, and what the answer leaves behind. The asker's only route runs east from it, so
/// an aircraft stopped on it leaves a standby; the rule noticed the request long ago unless a test says otherwise.
/// </summary>
public class TaxiAnswerTests
{
    private const string Rule = "answer-taxi-out";
    private const string Position = "OAK_GND";
    private const string Asker = "SWA1";
    private const string Blocker = "UAL1";
    private const string Holder = "ASA100";
    private const string WaitedForBefore = "DAL3";
    private const string Why = "ready to taxi answered with runway 30";
    private const double FirstAskedAt = 900;
    private const double HeardAt = 910;
    private const double Now = 1000;

    private static readonly TaxiGoal ToRunway30 = new("30", null);

    private readonly OneRoute _routes = new()
    {
        Only = new WordedRoute
        {
            Ticket = 21,
            Taxiways = ["T", "B"],
            Route = Route((1, 0, 0), (2, 1000, 0), (3, 2000, 0), (4, 3000, 0)),
            AgainstTheFlow = false,
            AvoidedTaxiways = [],
            LeavesToward = new FieldDirection(1, 0),
            HoldShortOf = null,
        },
    };
    private readonly WaitGraph _waits = new();
    private readonly Pacing _pacing = new(1, Position);
    private readonly AircraftMemories _memories = new();
    private readonly Desk _desk;
    private PilotAsk _ask = new(AskKind.TaxiOut) { HeardAtSeconds = HeardAt, FirstAskedAtSeconds = FirstAskedAt };
    private Reservation? _reservation;

    public TaxiAnswerTests()
    {
        _desk = new Desk(Position, _pacing, new InstructionNumbers(), _memories);
        Memory.StartThinking(Rule, HeardAt);
    }

    private AircraftMemory Memory => _memories.For(Asker);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TooEarly_AsksForNoRoute_AndKeepsTheThinkClock(bool isNoticed)
    {
        double heardAt = Now - Pacing.ThinkSeconds(Asker, Rule) + 0.001;
        _ask = _ask with { HeardAtSeconds = heardAt };
        AssertNothingIsJudged(isNoticed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PositionThatCannotTransmit_AsksForNoRoute_AndKeepsTheThinkClock(bool isNoticed)
    {
        _pacing.MarkTransmitted(Now - 1);
        AssertNothingIsJudged(isNoticed);
    }

    [Fact]
    public void Issued_GivesOneNumberedTaxi_AndClearsTheWaitAndTheEndlessOne()
    {
        RememberAnEndlessWait();

        TaxiReply reply = AnswerAt(Now);

        Assert.Equal(TaxiAnswerOutcome.Issued, reply.Outcome);
        IssuedInstruction issued = Assert.IsType<IssuedInstruction>(reply.Issued);
        Assert.Same(issued, Assert.Single(_desk.IssuedThisTick));
        Assert.Equal((1, Position, Asker), (issued.Number, issued.PositionId, issued.AircraftId));
        Assert.Equal(new Reason(Rule, Why), issued.Why);
        Instruction.Taxi taxi = Assert.IsType<Instruction.Taxi>(issued.Instruction);
        Assert.Equal((ToRunway30, 21), (taxi.Goal, taxi.Ticket));
        Assert.Equal(["T", "B"], taxi.Taxiways);
        Assert.Same(_routes.Only, reply.Route);
        Assert.Null(reply.Finding);
        Assert.Null(reply.HeldBy);
        Assert.Empty(_waits.WaitsOf(Asker));
        Assert.Null(Memory.EndlessWaitAskedAtSeconds);
        Assert.Equal(1, Memory.InFlight);
    }

    [Fact]
    public void DeskThatRefusesTheTaxi_LeavesTheWaitsAsTheyWere()
    {
        RememberAnEndlessWait();
        Memory.StopThinking(Rule);

        TaxiReply reply = AnswerAt(Now);

        Assert.Equal(new TaxiReply { Outcome = TaxiAnswerOutcome.NotSaid }, reply);
        Assert.Empty(_desk.IssuedThisTick);
        Assert.Single(_routes.Asked);
        Assert.Equal([WaitedForBefore], _waits.WaitsOf(Asker));
        Assert.Equal(FirstAskedAt, Memory.EndlessWaitAskedAtSeconds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Standby_IsGivenUnlessTheRequestIsAnswered_AndWaitsOnTheBlocker(bool isAnswered)
    {
        _waits.Set(Rule, Asker, WaitedForBefore);
        _ask = _ask with { Answered = isAnswered };

        TaxiReply reply = AnswerAt(Now, At(Blocker, 1500, 0));

        Assert.Equal((TaxiAnswerOutcome.Held, null, null), (reply.Outcome, reply.Finding, reply.Route));
        Assert.Equal([Blocker], _waits.WaitsOf(Asker));
        Assert.NotNull(Memory.HeldTaxi);
        Assert.Null(Memory.EndlessWaitAskedAtSeconds);
        if (isAnswered)
        {
            Assert.Null(reply.Issued);
            Assert.Empty(_desk.IssuedThisTick);
            return;
        }

        IssuedInstruction issued = Assert.IsType<IssuedInstruction>(reply.Issued);
        Assert.Same(issued, Assert.Single(_desk.IssuedThisTick));
        Assert.Equal(new Reason(Rule, $"taxi requested; standby: {Blocker} stopped on the route"), issued.Why);
        Instruction.Standby standby = Assert.IsType<Instruction.Standby>(issued.Instruction);
        Assert.Equal(StandbyCause.TrafficOnRoute, standby.Cause);
        Assert.Equal([Blocker], standby.Traffic);
    }

    [Theory]
    [InlineData(4.9, false)]
    [InlineData(5.0, true)]
    public void SameStandby_IsJudgedAgainOnlyAfterFiveSeconds(double later, bool isJudgedAgain)
    {
        _ask = _ask with { Answered = true };
        AnswerAt(Now, At(Blocker, 1500, 0));
        RememberedStandby? held = Memory.HeldTaxi;
        int asked = _routes.Asked.Count;
        ClearTheWaitAsTheReservationCheckDoes();

        TaxiReply reply = AnswerAt(Now + later, At(Blocker, 1500, 0));

        Assert.Equal(TaxiAnswerOutcome.Held, reply.Outcome);
        Assert.Equal(isJudgedAgain, _routes.Asked.Count > asked);
        Assert.Equal(isJudgedAgain, !ReferenceEquals(held, Memory.HeldTaxi));
        Assert.Equal([Blocker], _waits.WaitsOf(Asker));
    }

    /// <summary>
    /// No route can be put into words, so nobody is waited for; or the blocker waits on the asker and has a taxi request of its own open.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void WaitThatNeverEnds_IsFoundOnEveryAnswer_JudgedAgainOrNot(bool isAnswered, bool isCircle)
    {
        _waits.Set(Rule, Asker, WaitedForBefore);
        _ask = _ask with { Answered = isAnswered };
        AircraftPicture[] others = [];
        if (isCircle)
        {
            _waits.Set("another rule", Blocker, Asker);
            others = [At(Blocker, 1500, 0) with { Ask = new PilotAsk(AskKind.TaxiOut) }];
        }
        else
        {
            _routes.Only = null;
        }

        string detail = isCircle
            ? $"Taxi request held in a circle of waits: {Blocker} stopped on the route"
            : "Taxi request has no taxi route in words to 30";
        var finding = new Finding.EndlessTaxiWait(Position, Asker, FirstAskedAt, detail);
        string[] waitsOn = isCircle ? [Blocker] : [];

        TaxiReply first = AnswerAt(Now, others);

        Assert.Equal((TaxiAnswerOutcome.Held, finding), (first.Outcome, first.Finding));
        Assert.Equal(FirstAskedAt, Memory.EndlessWaitAskedAtSeconds);
        Assert.Equal(isAnswered, first.Issued is null);
        Assert.Equal(waitsOn, _waits.WaitsOf(Asker));

        int asked = _routes.Asked.Count;
        ClearTheWaitAsTheReservationCheckDoes();
        _ask = _ask with { Answered = true };
        _pacing.Reset();

        TaxiReply second = AnswerAt(Now + 4.9, others);

        Assert.Equal(asked, _routes.Asked.Count);
        Assert.Multiple(
            () => Assert.Equal((TaxiAnswerOutcome.Held, finding), (second.Outcome, second.Finding)),
            () => Assert.Equal(waitsOn, _waits.WaitsOf(Asker))
        );
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReservedAlley_GetsThePushStandbyOnce_AndRemembersNothing(bool isAnswered)
    {
        _ask = _ask with { Answered = isAnswered };
        _reservation = new Reservation(Holder, "8", new FieldPoint(0, 0), "OAK")
        {
            Alley = new HashSet<int> { 4 },
            RadiusFt = 600,
            WaitsOn = new HashSet<string>(StringComparer.Ordinal),
        };

        TaxiReply reply = AnswerAt(Now);

        Assert.Equal((TaxiAnswerOutcome.Held, null, null), (reply.Outcome, reply.Finding, reply.Route));
        Assert.Same(_reservation, reply.HeldBy);
        Assert.Equal([Holder], _waits.WaitsOf(Asker));
        Assert.Null(Memory.HeldTaxi);
        Assert.Null(Memory.EndlessWaitAskedAtSeconds);
        Assert.Equal(isAnswered ? 0 : 1, _desk.IssuedThisTick.Count);
        if (isAnswered)
        {
            Assert.Null(reply.Issued);
            return;
        }

        Instruction.Standby standby = Assert.IsType<Instruction.Standby>(reply.Issued?.Instruction);
        Assert.Equal((StandbyCause.PushingAhead, "8"), (standby.Cause, standby.Stand));
        Assert.Equal([Holder], standby.Traffic);
        Assert.Equal(new Reason(Rule, $"taxi requested; standby: {Holder} pushing off 8 ahead of you (it holds the alley)"), reply.Issued?.Why);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void PlaceOfTheAskerInThePicture_ChangesNothing(int place)
    {
        List<AircraftPicture> aircraft = [At(Blocker, 1500, 0), At("BAW2", 2500, 0)];
        AircraftPicture asker = AskerRow();
        aircraft.Insert(place, asker);

        TaxiReply reply = Answer(Pictures.Traffic(Now, [], aircraft), asker);

        Assert.Equal((TaxiAnswerOutcome.Held, 1), (reply.Outcome, reply.Issued?.Number));
        Instruction.Standby standby = Assert.IsType<Instruction.Standby>(reply.Issued?.Instruction);
        Assert.Equal(StandbyCause.SeveralOnRoute, standby.Cause);
        Assert.Equal([Blocker, "BAW2"], standby.Traffic);
        Assert.Equal(["BAW2", Blocker], _waits.WaitsOf(Asker).Order(StringComparer.Ordinal));
    }

    private void AssertNothingIsJudged(bool isNoticed)
    {
        RememberAnEndlessWait();
        if (!isNoticed)
        {
            Memory.StopThinking(Rule);
        }

        TaxiReply reply = AnswerAt(Now);

        Assert.Equal(new TaxiReply { Outcome = TaxiAnswerOutcome.NotSaid }, reply);
        Assert.Empty(_routes.Asked);
        Assert.Empty(_desk.IssuedThisTick);
        Assert.Equal((Rule, isNoticed ? HeardAt : Now), (Memory.ThinkingRule, Memory.ThinkingSinceSeconds));
        Assert.Equal([WaitedForBefore], _waits.WaitsOf(Asker));
        Assert.Equal(FirstAskedAt, Memory.EndlessWaitAskedAtSeconds);
    }

    /// <summary>The reservation check runs before every answer and clears the rule's wait, so each answer has to set it again.</summary>
    private void ClearTheWaitAsTheReservationCheckDoes() => _waits.Clear(Rule, Asker);

    private void RememberAnEndlessWait()
    {
        _waits.Set(Rule, Asker, WaitedForBefore);
        Memory.EndlessWaitAskedAtSeconds = FirstAskedAt;
    }

    private AircraftPicture AskerRow() => At(Asker, 0, 0) with { Ask = _ask };

    private TaxiReply AnswerAt(double now, params AircraftPicture[] others)
    {
        AircraftPicture asker = AskerRow();
        return Answer(Pictures.Traffic(now, [], [asker, .. others]), asker);
    }

    private TaxiReply Answer(TrafficPicture picture, AircraftPicture asker)
    {
        _desk.BeginTick(picture.NowSeconds, Desk.EffectGraceSeconds);
        var reservations = new Reservations();
        if (_reservation is not null)
        {
            reservations.Add(_reservation);
        }

        return TaxiAnswer.To(
            new TaxiRequest
            {
                Question = new TaxiQuestion
                {
                    Asker = asker,
                    Goal = ToRunway30,
                    Traffic = picture,
                    Routes = _routes,
                    IssuedTo = _ => null,
                    Waits = _waits,
                    EntersReservedAlley = _ => _reservation is not null,
                    ConditionFor = (_, _) => null,
                },
                Hold = new HoldQuestion
                {
                    Asker = asker,
                    Rule = Rule,
                    Reservations = reservations,
                    Waits = _waits,
                    YieldsOf = _ => [],
                },
                ReservationFound = () => _reservation,
                Why = Why,
                CanTransmit = _pacing.CanTransmit(picture.NowSeconds),
                Desk = _desk,
                Memory = Memory,
            }
        );
    }

    /// <summary>Finds the one route there is from where the aircraft stands, and never a way round it.</summary>
    private sealed class OneRoute : IRouteSearch
    {
        public WordedRoute? Only { get; set; }

        public List<RouteQuery> Asked { get; } = [];

        public RouteInMind? Find(RouteQuery query)
        {
            Asked.Add(query);
            return ((Only is { } route) && (query.BetweenEndsOf is null)) ? new RouteInMind(route.Ticket, route.Route) : null;
        }

        public WordedRoute? Word(RouteInMind route) => Only;
    }
}
