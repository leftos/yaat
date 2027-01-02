using Xunit;
using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// When Ground clears a crossing itself, when it asks the tower, and what becomes of a request. One aircraft waits at bar 10 of runway
/// 28R; whether its crossing is safe is given.
/// </summary>
public class RunwayCrossingTests
{
    private const string Aircraft = "AAL1";
    private const string Ground = "GND";
    private const string Tower = "TWR";
    private const int Bar = 10;
    private const double Window = 20;

    /// <summary>When the first pass sees the crossing.</summary>
    private const double Seen = 100;

    /// <summary>The first moment the think time is over.</summary>
    private static readonly double Thought = Seen + Pacing.ThinkSeconds(Aircraft, RunwayCrossing.RuleName);

    private readonly CrossingLedger _ledger = new();
    private readonly AircraftMemories _memories = new();
    private readonly SafetyGiven _safety = new();
    private readonly Desk _desk;
    private IReadOnlyList<InstructionReport> _reports = [];

    public RunwayCrossingTests()
    {
        _desk = new Desk(Ground, new Pacing(1, Ground), new InstructionNumbers(), _memories);
    }

    private AircraftMemory Memory => _memories.For(Aircraft);

    [Fact]
    public void CombinedPosition_ClearsASafeCrossing_OnceTheThinkTimeIsOver()
    {
        Assert.Equal(CrossingServed.Nothing, At(Seen, Combined));
        Assert.Equal(CrossingServed.Nothing, At(Math.BitDecrement(Thought), Combined));

        CrossingServed served = At(Thought, Combined);

        Assert.Equal((null, null), (served.Said, served.Overdue));
        Assert.Equal(Cross("combined position, runway 28R clear (no traffic); cross at B"), Told(served));
        Assert.Equal((AircraftIntent.CrossingIssued, Bar), (Memory.Intent, Memory.CrossingBarNode));
    }

    [Fact]
    public void ThinkTime_StartsOnlyOnceTheCrossingIsSafe()
    {
        _safety.IsSafe = false;
        At(Seen, Combined);
        At(Seen + 1000, Combined);

        _safety.IsSafe = true;
        Assert.Null(At(Seen + 1001, Combined).Issued);
        Assert.NotNull(At(Seen + 1001 + Pacing.ThinkMaxSeconds, Combined).Issued);
    }

    [Fact]
    public void RefusedCross_IsGivenAgainAfterItsBackoff()
    {
        At(Seen, Combined);
        IssuedInstruction first = At(Thought, Combined).Issued!;
        Report(first, ReportKind.Refused);

        double refusedAt = Thought + 1;
        Assert.Null(At(refusedAt, Combined).Issued);
        Assert.Equal(AircraftIntent.None, Memory.Intent);
        Assert.Null(At(refusedAt + AircraftMemory.RetryBackoffSeconds - 0.5, Combined).Issued);

        IssuedInstruction again = At(refusedAt + AircraftMemory.RetryBackoffSeconds, Combined).Issued!;
        Assert.Equal(first with { Number = first.Number + 1 }, again);
    }

    [Fact]
    public void GivenCross_LeavesNoStandingMark()
    {
        At(Seen, Combined);
        Assert.NotNull(At(Thought, Combined).Issued);

        Assert.False(_desk.IsStanding(RunwayCrossing.RuleName, Aircraft));
    }

    [Fact]
    public void StaffedTower_IsAsked_NotBeforeTheThinkTimeIsOver()
    {
        Assert.Equal(CrossingServed.Nothing, At(Seen, Staffed));
        Assert.Equal(CrossingServed.Nothing, At(Math.BitDecrement(Thought), Staffed));
        Assert.True(_ledger.IsEmpty);

        Assert.Equal(new CrossingServed(null, Requested("B"), null), At(Thought, Staffed));

        Assert.Equal(
            new CrossingRequest
            {
                AircraftId = Aircraft,
                BarNode = Bar,
                FieldId = "OAK",
                RunwayEndId = "28R",
                RunwayEnd = "28R",
                At = "B",
                RequestedBy = Ground,
                RequestedAtSeconds = Thought,
            },
            Assert.Single(_ledger.OpenRequests("OAK"))
        );
        Assert.Equal((AircraftIntent.CrossingRequested, Bar, Thought), (Memory.Intent, Memory.CrossingBarNode, Memory.CrossingAskedAtSeconds));
    }

    [Theory]
    [InlineData("B", "C", "B")]
    [InlineData(null, "C", "C")]
    [InlineData(null, null, "the hold-short")]
    public void Request_NamesTheTaxiwayAtTheBar_ElseTheAircraftsOwn(string? atBar, string? current, string named)
    {
        CrossingAsk ask = Staffed with { TaxiwayAtBar = atBar, CurrentTaxiway = current };
        At(Seen, ask);

        Assert.Equal(Requested(named), At(Thought, ask).Said);
    }

    [Fact]
    public void Clearance_WithNoTaxiwayKnown_NamesTheBar()
    {
        CrossingAsk ask = Combined with { CurrentTaxiway = null };
        At(Seen, ask);

        Assert.Equal(Cross("combined position, runway 28R clear (no traffic); cross at the bar"), Told(At(Thought, ask)));
    }

    [Fact]
    public void Request_AtNoKnownField_Throws()
    {
        CrossingAsk ask = Staffed with { FieldId = null };
        At(Seen, ask);

        Assert.Throws<InvalidOperationException>(() => At(Thought, ask));
    }

    [Fact]
    public void InactiveRunway_IsCrossedWithoutAsking()
    {
        CrossingAsk inactive = Staffed with { ActiveListKnown = true };
        At(Seen, inactive);

        CrossingServed served = At(Thought, inactive);

        Assert.Equal(Cross("runway 28R inactive, Local not asked; clear (no traffic); cross at B"), Told(served));
        Assert.Null(served.Said);
        Assert.True(_ledger.IsEmpty);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void RunwayNotKnownToBeInactive_IsAskedFor(bool listKnown, bool named, bool usedAhead)
    {
        CrossingAsk ask = Staffed with { ActiveListKnown = listKnown, ActiveListNamesIt = named, UsedAheadByAnother = usedAhead };
        At(Seen, ask);

        Assert.Equal(new CrossingServed(null, Requested("B"), null), At(Thought, ask));
    }

    [Fact]
    public void CrossingAskedFor_StaysWithTheTower_WhenTheRunwayTurnsInactive()
    {
        Ask();
        CrossingAsk inactive = Staffed with { ActiveListKnown = true };

        Assert.Equal(CrossingServed.Nothing, At(Thought + 50, inactive));

        _ledger.Approve(Aircraft, Bar, Tower, Thought + 50);
        Assert.Equal(Cross("Local approved, runway 28R clear (no traffic); cross at B"), Told(At(Thought + 51, inactive)));
    }

    [Fact]
    public void ApprovalNoLongerSafe_Waits()
    {
        Approve();
        _safety.IsSafe = false;

        Assert.Equal(CrossingServed.Nothing, At(Thought + 20, Staffed));
        Assert.NotNull(_ledger.ApprovalFor(Aircraft, Bar));

        _safety.IsSafe = true;
        Assert.NotNull(At(Thought + 21, Staffed).Issued);
    }

    [Fact]
    public void Approval_IsUsedOnce()
    {
        Approve();

        Assert.Equal(Cross("Local approved, runway 28R clear (no traffic); cross at B"), Told(At(Thought + 20, Staffed)));

        Assert.Null(_ledger.ApprovalFor(Aircraft, Bar));
        Assert.True(Assert.Single(_ledger.Approvals("OAK")).IsUsed);
    }

    [Fact]
    public void ApprovalTheFrequencyHasNoRoomFor_IsNotUsed()
    {
        Approve();

        Assert.Equal(CrossingServed.Nothing, At(Thought + 1, Staffed));

        Assert.NotNull(_ledger.ApprovalFor(Aircraft, Bar));
    }

    [Fact]
    public void ClearanceOnAnApproval_IsWaitedForUntilItsEffectDeadline_ThenAskedForAnew()
    {
        Approve();
        double given = Thought + 20;
        Report(At(given, Staffed).Issued!, ReportKind.Carried);

        Assert.Equal(CrossingServed.Nothing, At(given + Window, Staffed));
        Assert.Equal(Requested("B"), At(given + Window + 0.001, Staffed).Said);
    }

    [Fact]
    public void RefusedCrossOnAnApproval_IsAskedForAgain()
    {
        Approve();
        double given = Thought + 20;
        Report(At(given, Staffed).Issued!, ReportKind.Refused);

        At(given + 1, Staffed);
        Assert.True(_ledger.IsEmpty);

        Assert.Null(At(given + AircraftMemory.RetryBackoffSeconds, Staffed).Said);
        Assert.Equal(Requested("B"), At(given + 1 + AircraftMemory.RetryBackoffSeconds, Staffed).Said);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GroundsOwnClearanceAccepted_IsWaitedForUntilItsEffectDeadline_ThenGivenOnce(bool inactiveRunway)
    {
        CrossingAsk ask = inactiveRunway ? Staffed with { ActiveListKnown = true } : Combined;
        At(Seen, ask);
        Report(At(Thought, ask).Issued!, ReportKind.Accepted);

        Assert.Equal(CrossingServed.Nothing, At(Thought + (Window / 2), ask));
        Assert.Equal(CrossingServed.Nothing, At(Thought + Window, ask));

        double after = Thought + Window + 0.001;
        IssuedInstruction again = Assert.IsType<IssuedInstruction>(At(after, ask).Issued);
        Assert.Equal(new Instruction.Cross("28R"), again.Instruction);
        Report(again, ReportKind.Accepted);
        Assert.Equal(CrossingServed.Nothing, At(after + (Window / 2), ask));
    }

    [Fact]
    public void AnotherBarsCrossing_IsNotHeldByTheLastOnesDeadline()
    {
        At(Seen, Combined);
        Report(At(Thought, Combined).Issued!, ReportKind.Accepted);
        CrossingAsk next = Combined with { BarNode = Bar + 1 };

        IssuedInstruction? issued = At(Thought + (Window / 2), next).Issued ?? At(Thought + (Window / 2) + Pacing.ThinkMaxSeconds, next).Issued;

        Assert.NotNull(issued);
        Assert.Equal(Bar + 1, Memory.CrossingBarNode);
    }

    [Fact]
    public void RequestNotApproved_IsReportedAndMadeAgain_OncePerTimeout()
    {
        Ask();
        double overdue = Thought + RunwayCrossing.CoordinationTimeoutSeconds;

        Assert.Equal(CrossingServed.Nothing, At(overdue - 0.5, Staffed));
        Assert.Equal(new CrossingServed(null, Requested("B"), Timeout(Thought)), At(overdue, Staffed));
        Assert.Equal(CrossingServed.Nothing, At(overdue + 1, Staffed));
        Assert.Equal(CrossingServed.Nothing, At(overdue + RunwayCrossing.CoordinationTimeoutSeconds - 0.5, Staffed));
        Assert.Equal(new CrossingServed(null, Requested("B"), Timeout(overdue)), At(overdue + RunwayCrossing.CoordinationTimeoutSeconds, Staffed));
        Assert.Equal(Thought, Assert.Single(_ledger.OpenRequests("OAK")).RequestedAtSeconds);
    }

    [Fact]
    public void OverdueRequest_IsReportedWhileTheFrequencyIsBusy()
    {
        Ask();
        double overdue = Thought + RunwayCrossing.CoordinationTimeoutSeconds;
        _desk.BeginTick(overdue, Window);
        _desk.NoticeThoughtOver("probe", "UAL2");
        Assert.True(_desk.TryTransmit(_memories.For("UAL2"), "UAL2", "probe"));

        Assert.Equal(new CrossingServed(null, null, Timeout(Thought)), RunwayCrossing.Serve(Staffed, _desk, _ledger, _safety));
    }

    [Fact]
    public void RequestTheLedgerNoLongerHolds_IsMadeAfresh()
    {
        Ask();
        _ledger.Clear();

        Assert.Equal(new CrossingServed(null, Requested("B"), null), At(Thought + 20, Staffed));
    }

    [Fact]
    public void AircraftNoLongerWaitingToCross_IsForgotten_WithItsRequest()
    {
        Ask();
        _ledger.Request(Assert.Single(_ledger.OpenRequests("OAK")) with { AircraftId = "UAL2", RequestedBy = "GND2" });

        BeginPass(Thought + 1, waiting: false);

        Assert.Equal((AircraftIntent.None, null), (Memory.Intent, Memory.CrossingBarNode));
        Assert.Null(Memory.ThinkingRule);
        Assert.Equal("UAL2", Assert.Single(_ledger.OpenRequests("OAK")).AircraftId);
    }

    [Fact]
    public void AircraftNoLongerWaitingToCross_KeepsWhatElseWasDoneForIt()
    {
        Memory.SetIntent(AircraftIntent.TaxiIssued);
        BeginPass(Seen, waiting: false);
        Assert.Equal(AircraftIntent.TaxiIssued, Memory.Intent);

        Memory.SetIntent(AircraftIntent.CrossingIssued);
        Memory.MarkStanding(HandToLocal.RuleName, 1);
        BeginPass(Seen + 1, waiting: false);
        Assert.Equal(AircraftIntent.HandedToLocal, Memory.Intent);
    }

    private static CrossingAsk Combined => Staffed with { LocalStaffed = false };

    /// <summary>The crossing with the tower staffed and no list of active runways.</summary>
    private static CrossingAsk Staffed =>
        new()
        {
            AircraftId = Aircraft,
            FieldId = "OAK",
            BarNode = Bar,
            RunwayEndId = "28R",
            RunwayEnd = "28R",
            LocalStaffed = true,
            ActiveListKnown = false,
            ActiveListNamesIt = false,
            UsedAheadByAnother = false,
            TaxiwayAtBar = "B",
            CurrentTaxiway = "B",
        };

    /// <summary>Ground has asked for the crossing, at <see cref="Thought"/>.</summary>
    private void Ask()
    {
        At(Seen, Staffed);
        Assert.NotNull(At(Thought, Staffed).Said);
    }

    private void Approve()
    {
        Ask();
        _ledger.Approve(Aircraft, Bar, Tower, Thought);
    }

    private void Report(IssuedInstruction issued, ReportKind kind) => _reports = [new InstructionReport(issued.Number, kind, null)];

    private CrossingServed At(double nowSeconds, CrossingAsk ask)
    {
        BeginPass(nowSeconds, waiting: true);
        return RunwayCrossing.Serve(ask, _desk, _ledger, _safety);
    }

    private void BeginPass(double nowSeconds, bool waiting)
    {
        _desk.BeginTick(nowSeconds, Window);
        _desk.Settle(_reports);
        _reports = [];
        RunwayCrossing.BeginPass([Aircraft], new HashSet<string>(waiting ? [Aircraft] : [], StringComparer.Ordinal), _desk, _ledger);
    }

    private static (Instruction, Reason) Cross(string detail) => (new Instruction.Cross("28R"), new Reason(RunwayCrossing.RuleName, detail));

    private static (Instruction, Reason) Told(CrossingServed served)
    {
        IssuedInstruction issued = Assert.IsType<IssuedInstruction>(served.Issued);
        Assert.Equal((Ground, Aircraft), (issued.PositionId, issued.AircraftId));
        return (issued.Instruction, issued.Why);
    }

    private static CoordinationSaid Requested(string at) => new(CoordinationStep.Requested, Ground, Aircraft, "28R", at);

    private static Finding.CoordinationTimeout Timeout(double askedAtSeconds) => new(Ground, Aircraft, "28R", askedAtSeconds);

    private sealed class SafetyGiven : ICrossingChecks
    {
        public bool IsSafe { get; set; } = true;

        public bool IsThere(string aircraftId) => true;

        public CrossingCheck? CheckOf(string aircraftId, int barNode) =>
            new()
            {
                Question = new CrossingQuestion(aircraftId, 60, []),
                Runway = new RunwayPicture { Id = "28R/10L", Users = [] },
                CrosserHeld = !IsSafe,
                CrosserToBarFt = 0,
                Holders = [],
                OtherRunways = [],
                WaitingOnCrosser = [],
            };
    }
}
