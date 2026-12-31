using Xunit;
using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>The order the tower's rules run in at one desk, with a crossing and a departure both due.</summary>
public class LocalConductorTests
{
    private const string Tower = "OAK_TWR";
    private const string Crosser = "N152SP";
    private const string Departure = "SWA1234";
    private const int Bar = 10;

    /// <summary>When the departure, noticed at 600, has been thought about.</summary>
    private const double Due = 608;

    private readonly LocalConductor _conductor = new();
    private readonly CrossingLedger _ledger = new();
    private readonly Desk _desk = new(Tower, new Pacing(1, Tower), new InstructionNumbers(), new AircraftMemories());
    private readonly List<string> _events = [];

    [Fact]
    public void Crossing_IsApproved_BeforeTheDepartureIsHandedOver()
    {
        AskAt(Due - Pacing.ThinkSeconds(Crosser, ApproveCrossing.RuleName));
        Assert.Empty(Tick(600, Pictures.Departure(Departure)));
        _events.Clear();

        IReadOnlyList<CoordinationSaid> said = Tick(Due, Pictures.Departure(Departure));

        Assert.Equal([new CoordinationSaid(CoordinationStep.Approved, Tower, Crosser, "28R", "B")], said);
        Assert.Equal(["approve-crossing", "checked", "hand-to-departure", "picture, approved"], _events);
        Assert.Equal(Departure, Assert.Single(_desk.IssuedThisTick).AircraftId);
    }

    [Fact]
    public void Approval_IsSaid_WhenTheFrequencyIsTaken()
    {
        AskAt(0);
        _desk.BeginTick(600, Desk.EffectGraceSeconds);
        AircraftMemory other = _desk.MemoryOf("UAL2");
        _desk.NoticeThoughtOver("probe", "UAL2");
        Assert.True(_desk.TryTransmit(other, "UAL2", "probe"));

        IReadOnlyList<CoordinationSaid> said = _conductor.Evaluate(TickOf(600), _desk);

        Assert.Equal(CoordinationStep.Approved, Assert.Single(said).Step);
    }

    [Fact]
    public void EmptyLedgerAndEmptySky_DoNothing()
    {
        Assert.Empty(Tick(600));
        Assert.Empty(_desk.IssuedThisTick);
        Assert.Equal(["approve-crossing", "hand-to-departure", "picture"], _events);
    }

    private IReadOnlyList<CoordinationSaid> Tick(double nowSeconds, params AircraftPicture[] aircraft)
    {
        _desk.BeginTick(nowSeconds, Desk.EffectGraceSeconds);
        return _conductor.Evaluate(TickOf(nowSeconds, aircraft), _desk);
    }

    private LocalTick TickOf(double nowSeconds, params AircraftPicture[] aircraft) =>
        new(
            Tower,
            ["OAK"],
            nowSeconds,
            _ledger,
            new SafeChecks(_events),
            Stretches: null,
            () =>
            {
                _events.Add((_ledger.ApprovalFor(Crosser, Bar) is null) ? "picture" : "picture, approved");
                return Pictures.Traffic(nowSeconds, [Pictures.Tower(Tower, "OAK")], aircraft);
            },
            _events.Add
        );

    private void AskAt(double atSeconds) =>
        _ledger.Request(
            new CrossingRequest
            {
                AircraftId = Crosser,
                BarNode = Bar,
                FieldId = "OAK",
                RunwayEndId = "28R",
                RunwayEnd = "28R",
                At = "B",
                RequestedBy = "OAK_GND",
                RequestedAtSeconds = atSeconds,
            }
        );

    /// <summary>Every aircraft is there with nothing in its way.</summary>
    private sealed class SafeChecks(List<string> events) : ICrossingChecks
    {
        public bool IsThere(string aircraftId) => true;

        public CrossingCheck? CheckOf(string aircraftId, int barNode)
        {
            if (!events.Contains("checked"))
            {
                events.Add("checked");
            }

            return new CrossingCheck
            {
                Question = new CrossingQuestion(aircraftId, 60, []),
                Runway = new RunwayPicture { Id = "28R/10L", Users = [] },
                CrosserHeld = false,
                CrosserToBarFt = 0,
                Holders = [],
                OtherRunways = [],
                WaitingOnCrosser = [],
            };
        }
    }
}
