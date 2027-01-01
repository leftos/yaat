using Xunit;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Services;
using Yaat.ControllerAi.Waits;
using static Yaat.ControllerAi.Tests.RouteConflictTests;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// What the two rules that answer taxi requests do with a request at its turn: what they ask the host and in which order, what is to be
/// said, and what is left behind. The rule noticed the request long ago, and its think time is over, unless a test says otherwise.
/// </summary>
public class AnswerTaxiTests
{
    private const string Position = "OAK_GND";
    private const string Asker = "SWA1";
    private const string Holder = "ASA100";
    private const string WaitedForBefore = "DAL3";
    private const string OtherRule = "push-off-stand";
    private const int AlleyNode = 4;
    private const double FirstAskedAt = 900;
    private const double HeardAt = 910;
    private const double Now = 1000;

    private readonly RecordingHost _host = new();
    private readonly WaitGraph _waits = new();
    private readonly Pacing _pacing = new(1, Position);
    private readonly AircraftMemories _memories = new();
    private readonly Reservations _reservations = new();
    private readonly Desk _desk;
    private PilotAsk? _ask = new(AskKind.TaxiOut) { HeardAtSeconds = HeardAt, FirstAskedAtSeconds = FirstAskedAt };

    public AnswerTaxiTests()
    {
        _desk = new Desk(Position, _pacing, new InstructionNumbers(), _memories);
    }

    private AircraftMemory Memory => _memories.For(Asker);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NoGoal_ClearsTheWait_AndOnlyAPassedOverRequestIsOwedAStandby(bool isOut)
    {
        TaxiRequestRule rule = RuleOf(isOut);
        string goalAsked = isOut ? "runway" : "stand";
        _host.Runway = null;
        _host.Stand = new ArrivalStand(null, "8 is taken and no other spot fits");
        _waits.Set(rule.Name, Asker, WaitedForBefore);

        TaxiServed served = Serve(rule, Now);

        Assert.Equal(new TaxiServed { HasNoGoal = true }, served);
        Assert.Empty(_waits.WaitsOf(Asker));
        Assert.Equal([goalAsked], _host.Calls);

        PassOver(rule);
        TaxiServed owed = Serve(rule, Now + 20);

        Assert.True(owed.HasNoGoal);
        StandbyAnswer standby = Assert.IsType<StandbyAnswer>(owed.Standby);
        Assert.Equal(StandbyCause.NotSaid, standby.Instruction.Cause);
        string why = isOut ? "no runway in use resolved" : "8 is taken and no other spot fits";
        Assert.Equal(new Reason(rule.Name, $"taxi requested; standby: passed over earlier, {why}"), standby.Why);
        Assert.Empty(_desk.IssuedThisTick);
    }

    [Fact]
    public void PassedOver_IsOwedThePlainStandbyUntilItIsSaid()
    {
        var rule = new AnswerTaxiOut();
        PassOver(rule);
        Assert.True(rule.KeepsDeferralFor(Asker));
        _host.Runway = null;

        Assert.NotNull(Serve(rule, Now + 20).Standby);
        StandbyAnswer standby = Assert.IsType<StandbyAnswer>(Serve(rule, Now + 21).Standby);
        rule.NoteSaid(AskerRow(), standby);

        Assert.Null(Serve(rule, Now + 22).Standby);
    }

    [Fact]
    public void RequestNotThoughtThrough_IsNotPassedOver()
    {
        var rule = new AnswerTaxiOut();
        _ask = _ask! with { HeardAtSeconds = Now - 1 };
        _pacing.MarkTransmitted(Now - 1);

        Assert.Equal(TaxiAnswerOutcome.NotSaid, Serve(rule, Now).Answer?.Outcome);

        Assert.False(rule.KeepsDeferralFor(Asker));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AskerThatCannotBeToldAnything_OrAsksNothing_AsksTheHostNothing(bool isOut, bool isInFlight)
    {
        TaxiRequestRule rule = RuleOf(isOut);
        Reserve();
        _waits.Set(rule.Name, Asker, WaitedForBefore);
        if (isInFlight)
        {
            Memory.MarkIssued(7, Now - 1, 100, false);
        }
        else
        {
            _ask = null;
        }

        Assert.Equal(new TaxiServed(), Serve(rule, Now));

        Assert.Empty(_host.Calls);
        Assert.Equal([WaitedForBefore], _waits.WaitsOf(Asker));
    }

    [Fact]
    public void TaxiOut_IsIssuedToTheRunway_WithNoRoughRouteWhenNothingIsReserved()
    {
        TaxiReply reply = Assert.IsType<TaxiReply>(Serve(new AnswerTaxiOut(), Now).Answer);

        Assert.Equal(["runway", "find", "word"], _host.Calls);
        Assert.Equal(TaxiAnswerOutcome.Issued, reply.Outcome);
        Instruction.Taxi taxi = Assert.IsType<Instruction.Taxi>(reply.Issued?.Instruction);
        Assert.Equal(new TaxiGoal("30", null), taxi.Goal);
        Assert.Equal(new Reason("answer-taxi-out", "ready to taxi answered with runway 30 (west flow)"), reply.Issued?.Why);
        Assert.Equal(AircraftIntent.TaxiIssued, Memory.Intent);
    }

    [Fact]
    public void TaxiIn_IsIssuedToTheRepickedStand()
    {
        _host.Stand = new ArrivalStand("9", "8 is taken; re-picked 9");

        TaxiReply reply = Assert.IsType<TaxiReply>(Serve(new AnswerTaxiIn(), Now).Answer);

        Assert.Equal(["stand", "find", "word"], _host.Calls);
        Instruction.Taxi taxi = Assert.IsType<Instruction.Taxi>(reply.Issued?.Instruction);
        Assert.Equal(new TaxiGoal(null, "9"), taxi.Goal);
        Assert.Equal(new Reason("answer-taxi-in", "8 is taken; re-picked 9"), reply.Issued?.Why);
        Assert.Equal(AircraftIntent.TaxiInIssued, Memory.Intent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeldForAPush_WaitsOnTheHolder_AndNothingElseIsAsked(bool isOut)
    {
        TaxiRequestRule rule = RuleOf(isOut);
        Reservation reservation = Reserve();
        _host.Rough = IntoTheAlley();

        TaxiServed served = Serve(rule, Now);

        Assert.Equal([isOut ? "runway" : "stand", "rough"], _host.Calls);
        Assert.Same(reservation, served.HeldBy);
        Assert.Null(served.Answer);
        StandbyAnswer standby = Assert.IsType<StandbyAnswer>(served.Standby);
        Assert.Equal((StandbyCause.PushingAhead, "8"), (standby.Instruction.Cause, standby.Instruction.Stand));
        Assert.Equal([Holder], _waits.WaitsOf(Asker));
        Assert.Equal(AircraftIntent.None, Memory.Intent);

        rule.NoteSaid(AskerRow(), standby);
        Assert.False(rule.KeepsDeferralFor(Asker));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NotHeld_ClearsTheWait_EvenWhenTheAnswerIsNotSaid(bool isOut)
    {
        TaxiRequestRule rule = RuleOf(isOut);
        Reserve();
        _waits.Set(rule.Name, Asker, Holder);
        _ask = _ask! with { HeardAtSeconds = Now - 1 };

        TaxiServed served = Serve(rule, Now);

        Assert.Equal([isOut ? "runway" : "stand", "rough"], _host.Calls);
        Assert.Equal(TaxiAnswerOutcome.NotSaid, served.Answer?.Outcome);
        Assert.Empty(_waits.WaitsOf(Asker));
    }

    [Fact]
    public void RouteInWordsThatAloneEntersTheAlley_IsHeldByItsReservation()
    {
        Reservation reservation = Reserve();
        _host.Worded = _host.Worded with { Route = IntoTheAlley() };

        TaxiReply reply = Assert.IsType<TaxiReply>(Serve(new AnswerTaxiOut(), Now).Answer);

        Assert.Equal(["runway", "rough", "find", "word"], _host.Calls);
        Assert.Equal(TaxiAnswerOutcome.Held, reply.Outcome);
        Assert.Same(reservation, reply.HeldBy);
        Assert.Equal([Holder], _waits.WaitsOf(Asker));
        Assert.Equal(AircraftIntent.None, Memory.Intent);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BeginPass_ForgetsTheAircraftItDoesNotAnswer_AndLeavesOtherRulesWaits(bool isAnswered)
    {
        const string pusher = "UAL300";
        var rule = new AnswerTaxiOut();
        PassOver(rule);
        _waits.Set(rule.Name, Asker, WaitedForBefore);
        _waits.Set(OtherRule, pusher, WaitedForBefore);
        _memories.For(pusher).StartThinking(OtherRule, Now);
        var answered = new HashSet<string>(StringComparer.Ordinal);
        if (isAnswered)
        {
            answered.Add(Asker);
        }

        rule.BeginPass([Asker, pusher], answered, _desk, _waits);

        Assert.Equal(isAnswered ? rule.Name : null, Memory.ThinkingRule);
        Assert.Equal(isAnswered, rule.KeepsDeferralFor(Asker));
        Assert.Equal(isAnswered, _waits.WaitsOf(Asker).Any());
        Assert.Equal(OtherRule, _memories.For(pusher).ThinkingRule);
        Assert.Equal([WaitedForBefore], _waits.WaitsOf(pusher));
    }

    [Fact]
    public void BeginPass_ForgetsAPassedOverAircraftThatLeft()
    {
        var rule = new AnswerTaxiOut();
        PassOver(rule);
        _waits.Set(rule.Name, Asker, WaitedForBefore);

        rule.BeginPass([], new HashSet<string>(StringComparer.Ordinal), _desk, _waits);

        Assert.False(rule.KeepsDeferralFor(Asker));
        Assert.Empty(_waits.WaitsOf(Asker));
    }

    [Fact]
    public void Reset_ForgetsThePassedOver()
    {
        var rule = new AnswerTaxiOut();
        PassOver(rule);

        rule.Reset();

        Assert.False(rule.KeepsDeferralFor(Asker));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void PlaceOfTheAskerInThePicture_ChangesNothing(int place)
    {
        var rule = new AnswerTaxiOut();
        List<AircraftPicture> aircraft = [At("BAW2", 2500, 0), At("UAL1", 1500, 0)];
        aircraft.Insert(place, AskerRow());

        TaxiReply reply = Assert.IsType<TaxiReply>(Serve(rule, Pictures.Traffic(Now, [], aircraft)).Answer);

        Assert.Equal(["runway", "find", "word", "find"], _host.Calls);
        Assert.Equal((TaxiAnswerOutcome.Held, 1), (reply.Outcome, reply.Issued?.Number));
        Instruction.Standby standby = Assert.IsType<Instruction.Standby>(reply.Issued?.Instruction);
        Assert.Equal(["UAL1", "BAW2"], standby.Traffic);
    }

    private static TaxiRequestRule RuleOf(bool isOut) => isOut ? new AnswerTaxiOut() : new AnswerTaxiIn();

    private static FieldRoute IntoTheAlley() => Route((1, 0, 0), (AlleyNode, 1000, 0));

    private AircraftPicture AskerRow() => At(Asker, 0, 0) with { Ask = _ask };

    private Reservation Reserve()
    {
        var reservation = new Reservation(Holder, "8", new FieldPoint(0, 0), AskerRow().FieldId!)
        {
            Alley = new HashSet<int> { AlleyNode },
            RadiusFt = 600,
            WaitsOn = new HashSet<string>(StringComparer.Ordinal),
        };
        _reservations.Add(reservation);
        return reservation;
    }

    /// <summary>Serves the request while another transmission holds the frequency; the host's calls are then forgotten.</summary>
    private void PassOver(TaxiRequestRule rule)
    {
        (DepartureRunway? runway, ArrivalStand stand) = (_host.Runway, _host.Stand);
        (_host.Runway, _host.Stand) = (new DepartureRunway("30", "west flow"), new ArrivalStand("8", "asked for"));
        _pacing.MarkTransmitted(Now - 1);
        Assert.Equal(TaxiAnswerOutcome.NotSaid, Serve(rule, Now).Answer?.Outcome);
        (_host.Runway, _host.Stand) = (runway, stand);
        _host.Calls.Clear();
    }

    private TaxiServed Serve(TaxiRequestRule rule, double now) => Serve(rule, Pictures.Traffic(now, [], [AskerRow()]));

    private TaxiServed Serve(TaxiRequestRule rule, TrafficPicture picture)
    {
        Memory.StartThinking(rule.Name, HeardAt);
        _desk.BeginTick(picture.NowSeconds, Desk.EffectGraceSeconds);
        return rule.Serve(
            new TaxiTurn
            {
                Asker = picture.AircraftOf(Asker),
                Traffic = picture,
                Desk = _desk,
                Memory = Memory,
                CanTransmit = _pacing.CanTransmit(picture.NowSeconds),
                Reservations = _reservations,
                Waits = _waits,
                YieldsOf = _ => [],
                IssuedTo = _ => null,
                Host = _host,
            }
        );
    }

    /// <summary>A host that notes each question in order. Its one route runs east, clear of the alley, and there is no way round it.</summary>
    private sealed class RecordingHost : ITaxiAnswerHost, IRouteSearch
    {
        public List<string> Calls { get; } = [];

        public DepartureRunway? Runway { get; set; } = new("30", "west flow");

        public ArrivalStand Stand { get; set; } = new("8", "asked for");

        public FieldRoute? Rough { get; set; } = Route((1, 0, 0), (2, 1000, 0));

        public WordedRoute Worded { get; set; } =
            new()
            {
                Ticket = 21,
                Taxiways = ["T", "B"],
                Route = Route((1, 0, 0), (2, 1000, 0), (3, 2000, 0), (5, 3000, 0)),
                AgainstTheFlow = false,
                AvoidedTaxiways = [],
                LeavesToward = new FieldDirection(1, 0),
                HoldShortOf = null,
            };

        public IRouteSearch Routes => this;

        public DepartureRunway? DepartureRunwayOf(string aircraftId) => Note("runway", aircraftId, Runway);

        public ArrivalStand ArrivalStandOf(string aircraftId) => Note("stand", aircraftId, Stand);

        public FieldRoute? RoughRoute(string aircraftId, TaxiGoal goal) => Note("rough", aircraftId, Rough);

        public TrafficConditionForm? ConditionFor(ConditionQuery query) => Note<TrafficConditionForm?>("condition", query.AircraftId, null);

        public RouteInMind? Find(RouteQuery query) =>
            Note("find", query.AircraftId, (query.BetweenEndsOf is null) ? new RouteInMind(Worded.Ticket, Worded.Route) : null);

        public WordedRoute? Word(RouteInMind route) => Note("word", Asker, Worded);

        private T Note<T>(string call, string aircraftId, T answer)
        {
            Assert.Equal(Asker, aircraftId);
            Calls.Add(call);
            return answer;
        }
    }
}
