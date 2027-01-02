using Xunit;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Services;
using Yaat.ControllerAi.Waits;
using static Yaat.ControllerAi.Tests.RouteConflictTests;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// The answer to a pilot who holds under a GIVEWAY for traffic that has stopped. The asker drives east along 3,000 ft of taxiway; both
/// aircraft have 100 ft of span, so the traffic stands clear of the route from 125 ft on.
/// </summary>
public class AnswerStoppedGiveWayTests
{
    private const string Position = "OAK_GND";
    private const string Asker = "SWA1";
    private const string Stopped = "UAL1";
    private const string InLine = "DAL3";
    private const double FirstAskedAt = 900;
    private const double Now = 1000;
    private const double ClearFt = 130;
    private const double WithinTheRoomFt = 120;

    private static readonly FieldDirection AcrossTheRoute = new(0, 1);
    private static readonly FieldDirection East = new(1, 0);

    private readonly AnswerStoppedGiveWay _rule = new();
    private readonly WaitGraph _waits = new();
    private readonly Pacing _pacing = new(1, Position);
    private readonly AircraftMemories _memories = new();
    private readonly Desk _desk;
    private bool _isAnswered;
    private double _askerEastFt;

    public AnswerStoppedGiveWayTests()
    {
        _desk = new Desk(Position, _pacing, new InstructionNumbers(), _memories);
    }

    [Fact]
    public void StandingClearOfTheRoute_IsToldToGoOn()
    {
        StoppedGiveWayReply reply = ServeAt(Now, Traffic(ClearFt));

        Assert.IsType<Instruction.Resume>(reply.Issued?.Instruction);
        Assert.Empty(_waits.WaitsOf(Asker));
    }

    [Fact]
    public void StandingAcrossWithinTheRoom_StandsBy()
    {
        StoppedGiveWayReply reply = ServeAt(Now, Traffic(WithinTheRoomFt));

        AssertStandsByFor(Stopped, reply);
    }

    [Fact]
    public void Standby_IsSaidOnce()
    {
        AssertStandsByFor(Stopped, ServeAt(Now, Traffic(0)));
        CarriedOut();

        for (int later = 1; later <= 60; later++)
        {
            Assert.Null(ServeAt(Now + later, Traffic(0)).Issued);
        }

        Assert.Equal([Stopped], _waits.WaitsOf(Asker));
    }

    [Fact]
    public void ClearLater_IsToldToGoOn_OnceItIsJudgedAgain()
    {
        ServeAt(Now, Traffic(0));
        CarriedOut();
        ServeAt(Now + 20, Traffic(0));

        Assert.Null(ServeAt(Now + 24.9, Traffic(ClearFt)).Issued);
        Assert.IsType<Instruction.Resume>(ServeAt(Now + 25, Traffic(ClearFt)).Issued?.Instruction);
        Assert.Empty(_waits.WaitsOf(Asker));
    }

    [Fact]
    public void TrafficWithNoPosition_StandsBy()
    {
        StoppedGiveWayReply reply = ServeAt(Now, Traffic(ClearFt) with { Position = null, Facing = null });

        AssertStandsByFor(Stopped, reply);
    }

    /// <summary>
    /// The stopped aircraft has pulled past the route, and the one in line behind it stands across it: no route check sees that one, since
    /// it faces across and nothing says when it drives.
    /// </summary>
    [Fact]
    public void LineBehindItAcrossTheRoute_StandsBy()
    {
        AircraftPicture behind = At(InLine, 1500, 0) with { Facing = AcrossTheRoute, HeldUpBy = [new HeldUp(Stopped, HoldCause.Yields)] };

        StoppedGiveWayReply reply = ServeAt(Now, behind, Traffic(ClearFt));

        AssertStandsByFor(InLine, reply);
        Assert.Equal([InLine, Stopped], _waits.WaitsOf(Asker).Order(StringComparer.Ordinal));
    }

    /// <summary>The stopped aircraft is to drive across the route, and a wider one is held up ahead of it on the same way in.</summary>
    [Fact]
    public void WiderOneHeldUpAheadForTheSameCrossing_StandsBy()
    {
        FieldRoute across = Route((21, 1000, -2000), (22, 1000, -1000), (2, 1000, 0), (23, 1000, 1000));
        AircraftPicture stopped = At(Stopped, 1000, -1500) with { Facing = AcrossTheRoute, Route = across };
        AircraftPicture wider = At(InLine, 1000, -300) with
        {
            Kind = stopped.Kind with { WingspanFt = 200 },
            Facing = AcrossTheRoute,
            Route = across with { LegsDriven = 1 },
        };

        AssertStandsByFor(Stopped, ServeAt(Now, wider, stopped));
    }

    [Fact]
    public void OneBehindTheAskerThatAlsoGivesWay_DoesNotHoldHim()
    {
        _askerEastFt = 500;
        AircraftPicture behind = At(InLine, 300, 0) with { Facing = East, HeldUpBy = [new HeldUp(Stopped, HoldCause.ToldToGiveWay)] };

        StoppedGiveWayReply reply = ServeAt(Now, behind, Traffic(ClearFt));

        Assert.IsType<Instruction.Resume>(reply.Issued?.Instruction);
    }

    [Theory]
    [InlineData(PlaceKind.HoldingInPosition)]
    [InlineData(PlaceKind.HoldingAfterPush)]
    public void OneStandingBehindTheAskerFacingTheOtherWay_DoesNotHoldHim(PlaceKind place)
    {
        _askerEastFt = 500;
        AircraftPicture behind = At(InLine, 300, 0) with { Place = new Place(place, null) };

        StoppedGiveWayReply reply = ServeAt(Now, behind, Traffic(ClearFt));

        Assert.IsType<Instruction.Resume>(reply.Issued?.Instruction);
    }

    /// <summary>Beside the asker, on what is left of the leg he is on, and on the next leg.</summary>
    [Theory]
    [InlineData(500, WithinTheRoomFt)]
    [InlineData(800, 0)]
    [InlineData(1500, 0)]
    public void OneInTheWayOfWhatIsLeft_StandsBy(double eastFt, double northFt)
    {
        _askerEastFt = 500;

        StoppedGiveWayReply reply = ServeAt(Now, At(InLine, eastFt, northFt), Traffic(ClearFt));

        AssertStandsByFor(InLine, reply);
    }

    [Fact]
    public void BlockerGoneBeforeTheNextJudgement_IsNotNamedAgain()
    {
        _askerEastFt = 500;
        _isAnswered = true;
        Assert.Equal([InLine], ServeAt(Now, At(InLine, 800, 0), Traffic(ClearFt)).Standby?.Blockers);
        _isAnswered = false;

        StoppedGiveWayReply reply = ServeAt(Now + 4, Traffic(ClearFt));

        Assert.IsType<Instruction.Resume>(reply.Issued?.Instruction);
    }

    private static AircraftPicture Traffic(double asideFt) => At(Stopped, 1500, asideFt) with { Facing = AcrossTheRoute };

    private static void AssertStandsByFor(string blocker, StoppedGiveWayReply reply)
    {
        Instruction.Standby standby = Assert.IsType<Instruction.Standby>(reply.Issued?.Instruction);
        Assert.Equal(StandbyCause.TrafficOnRoute, standby.Cause);
        Assert.Equal([blocker], standby.Traffic);
    }

    private void CarriedOut()
    {
        AircraftMemory memory = _memories.For(Asker);
        memory.Settle(new InstructionReport(Assert.IsType<long>(memory.InFlight), ReportKind.Carried, null), Now);
        _isAnswered = true;
    }

    private StoppedGiveWayReply ServeAt(double now, params AircraftPicture[] others)
    {
        AircraftPicture asker = At(Asker, _askerEastFt, 0) with
        {
            Ask = new PilotAsk(AskKind.PastStoppedTraffic)
            {
                Answered = _isAnswered,
                HeardAtSeconds = FirstAskedAt,
                FirstAskedAtSeconds = FirstAskedAt,
            },
            HeldUpBy = [new HeldUp(Stopped, HoldCause.ToldToGiveWay)],
            Place = new Place(PlaceKind.Taxiing, null),
            Route = Route((1, 0, 0), (2, 1000, 0), (3, 2000, 0), (4, 3000, 0)),
        };
        TrafficPicture picture = Pictures.Traffic(now, [], [.. others.Append(asker).OrderBy(aircraft => aircraft.Id, StringComparer.Ordinal)]);
        _desk.BeginTick(now, Desk.EffectGraceSeconds);
        return _rule.Serve(
            new TaxiTurn
            {
                Asker = asker,
                Traffic = picture,
                Desk = _desk,
                Memory = _memories.For(Asker),
                CanTransmit = _pacing.CanTransmit(now),
                Reservations = new Reservations(),
                Waits = _waits,
                YieldsOf = _ => [],
                IssuedTo = _ => null,
                Host = new NoHost(),
            }
        );
    }

    /// <summary>The answer is decided from the picture alone: asking the host anything fails the test.</summary>
    private sealed class NoHost : ITaxiAnswerHost
    {
        public IRouteSearch Routes => throw new InvalidOperationException("asked for a route search");

        public DepartureRunway? DepartureRunwayOf(string aircraftId) => throw new InvalidOperationException("asked for a runway");

        public ArrivalStand ArrivalStandOf(string aircraftId) => throw new InvalidOperationException("asked for a stand");

        public FieldRoute? RoughRoute(string aircraftId, TaxiGoal goal) => throw new InvalidOperationException("asked for a route");

        public TrafficConditionForm? ConditionFor(ConditionQuery query) => throw new InvalidOperationException("asked for a condition");
    }
}
