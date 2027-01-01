using Xunit;
using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Rules;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// The exchange over a stretch the tower owns: when Ground asks for it, what the tower's answer lets it do, and what becomes of a request.
/// One aircraft waits at hold 10 short of the west end; whether the stretch is safe is given.
/// </summary>
public class BorrowStretchTests
{
    private const string Aircraft = "AAL1";
    private const string Ground = "GND";
    private const string Tower = "TWR";
    private const string WestEnd = "West end";
    private const int Hold = 10;
    private const double Window = 20;

    /// <summary>When the first pass sees the aircraft near its hold.</summary>
    private const double Seen = 100;

    /// <summary>The first moment the think time is over.</summary>
    private static readonly double Thought = Seen + Pacing.ThinkSeconds(Aircraft, BorrowStretch.RuleName);

    /// <summary>When the tower has thought a request made at <see cref="Thought"/> over.</summary>
    private static readonly double Answered = Thought + Pacing.ThinkMaxSeconds;

    private readonly StretchLedger _ledger = new();
    private readonly AircraftMemories _memories = new();
    private readonly StretchesGiven _checks = new();
    private readonly Desk _desk;
    private IReadOnlyList<InstructionReport> _reports = [];

    public BorrowStretchTests()
    {
        _desk = new Desk(Ground, new Pacing(1, Ground), new InstructionNumbers(), _memories);
    }

    [Fact]
    public void StaffedTower_IsAskedOnce_WhenTheThinkTimeIsOver()
    {
        Assert.Equal(StretchServed.Nothing, At(Seen, Staffed));
        Assert.Equal(StretchServed.Nothing, At(Math.BitDecrement(Thought), Staffed));
        Assert.True(_ledger.IsEmpty);

        Assert.Equal(new StretchServed(null, Requested, null), At(Thought, Staffed));
        Assert.Equal(StretchServed.Nothing, At(Thought + 30, Staffed));

        Assert.Equal(
            new StretchRequest
            {
                AircraftId = Aircraft,
                HoldNode = Hold,
                FieldId = "SFO",
                Stretch = WestEnd,
                RequestedBy = Ground,
                RequestedAtSeconds = Thought,
                LastAskedAtSeconds = Thought,
            },
            Assert.Single(_ledger.OpenRequests("SFO"))
        );
    }

    [Fact]
    public void AircraftBeyondThePreClearDistance_IsNotAskedFor_AndItsThinkTimeHasNotStarted()
    {
        StretchAsk far = Staffed with { DistanceFt = RunwayClaims.PreClearDistanceFt + 1 };
        At(Seen, far);
        Assert.Equal(StretchServed.Nothing, At(Seen + 1000, far));

        StretchAsk near = far with { DistanceFt = RunwayClaims.PreClearDistanceFt };
        Assert.Equal(StretchServed.Nothing, At(Seen + 1001, near));
        Assert.Equal(Requested, At(Seen + 1001 + Pacing.ThinkMaxSeconds, near).Said);
    }

    [Fact]
    public void ApprovedAndStillSafe_IsReleased_Once()
    {
        Ask();
        Assert.Equal(CoordinationStep.Approved, Assert.Single(Local(Answered)).Step);

        StretchServed served = At(Answered, Staffed);

        Assert.Equal((null, null), (served.Said, served.Overdue));
        Assert.Equal((Aircraft, new Instruction.Resume()), (served.Issued!.AircraftId, served.Issued.Instruction));
        Assert.Equal(new Reason(BorrowStretch.RuleName, "Local approved, West end clear of departures; resume taxi"), served.Issued.Why);
        Assert.Null(_ledger.ApprovalFor(Aircraft, Hold));

        Report(served.Issued, ReportKind.Accepted);
        Assert.Equal(StretchServed.Nothing, At(Answered + 10, Staffed));
    }

    [Fact]
    public void ApprovalTurnedUnsafe_ReleasesNobody_AndIsTakenBack_ThenGivenAgain()
    {
        Ask();
        Local(Answered);
        _checks.Blocks[WestEnd] = new StretchBlock(StretchBlockCause.ClearedForTakeoff, "UAL1");

        Assert.Equal(StretchServed.Nothing, At(Answered, Staffed));
        Assert.Equal(CoordinationStep.Withdrawn, Assert.Single(Local(Answered + 1)).Step);
        Assert.Equal(StretchServed.Nothing, At(Answered + 2, Staffed));

        _checks.Blocks.Clear();
        Assert.Equal(CoordinationStep.Approved, Assert.Single(Local(Answered + 3)).Step);
        Assert.NotNull(At(Answered + 3, Staffed).Issued);
    }

    [Fact]
    public void NobodyOnLocal_GroundJudgesTheSameSafetyItself()
    {
        StretchAsk combined = Staffed with { LocalStaffed = false };
        _checks.Blocks[WestEnd] = new StretchBlock(StretchBlockCause.Rolling, "UAL1");
        At(Seen, combined);
        Assert.Equal(StretchServed.Nothing, At(Seen + 1000, combined));

        _checks.Blocks.Clear();
        At(Seen + 1001, combined);
        StretchServed served = At(Seen + 1001 + Pacing.ThinkMaxSeconds, combined);

        Assert.Equal(new Instruction.Resume(), served.Issued!.Instruction);
        Assert.Equal("combined position, West end clear of departures; resume taxi", served.Issued.Why.Detail);
        Assert.True(_ledger.IsEmpty);

        Report(served.Issued, ReportKind.Accepted);
        Assert.Equal(StretchServed.Nothing, At(Seen + 1001 + Pacing.ThinkMaxSeconds + 10, combined));
    }

    /// <summary>
    /// The runways turned while the aircraft waited: it goes unasked, at the pace of any release, once the last departure is out of the way.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StretchNoLongerBorrowed_IsReleasedUnasked_Once(bool localStaffed)
    {
        StretchAsk own = Staffed with { IsBorrowed = false, LocalStaffed = localStaffed };
        _checks.Blocks[WestEnd] = new StretchBlock(StretchBlockCause.Rolling, "UAL1");
        Assert.Equal(StretchServed.Nothing, At(Seen, own));
        Assert.Equal(StretchServed.Nothing, At(Thought, own));

        _checks.Blocks.Clear();
        At(Thought + 100, own);
        StretchServed served = At(Thought + 100 + Pacing.ThinkMaxSeconds, own);

        Assert.Equal((null, null), (served.Said, served.Overdue));
        Assert.Equal(new Instruction.Resume(), served.Issued!.Instruction);
        Assert.Equal(new Reason(BorrowStretch.RuleName, "West end no longer borrowed; resume taxi"), served.Issued.Why);
        Assert.True(_ledger.IsEmpty);

        Report(served.Issued, ReportKind.Accepted);
        Assert.Equal(StretchServed.Nothing, At(Thought + 100 + Pacing.ThinkMaxSeconds + 10, own));
    }

    [Fact]
    public void LocalLeaving_LetsGroundReleaseTheAircraftItAskedFor()
    {
        Ask();

        Assert.NotNull(At(Answered, Staffed with { LocalStaffed = false }).Issued);

        Assert.Empty(_ledger.OpenRequests("SFO"));
    }

    [Fact]
    public void NoAnswerInTime_IsAFinding_AndIsAskedAgain_OncePerTimeout()
    {
        Ask();
        double due = Thought + RunwayCrossing.CoordinationTimeoutSeconds;
        Assert.Equal(StretchServed.Nothing, At(Math.BitDecrement(due), Staffed));

        StretchServed served = At(due, Staffed);

        Assert.Equal(Requested, served.Said);
        Assert.Equal((Ground, Aircraft, Thought), (served.Overdue!.PositionId, served.Overdue.AircraftId, served.Overdue.AskedAtSeconds));
        Assert.Contains(WestEnd, served.Overdue.Detail, StringComparison.Ordinal);
        Assert.Equal(StretchServed.Nothing, At(due + 1, Staffed));
        Assert.Equal(Thought, Assert.Single(_ledger.OpenRequests("SFO")).RequestedAtSeconds);
        Assert.Equal(due, At(due + RunwayCrossing.CoordinationTimeoutSeconds, Staffed).Overdue!.AskedAtSeconds);
    }

    [Fact]
    public void RefusedRelease_IsAskedForAgainAfterItsBackoff_AndReleasedOnANewApproval()
    {
        Ask();
        Local(Answered);
        Report(At(Answered, Staffed).Issued!, ReportKind.Refused);

        double refusedAt = Answered + 1;
        double again = refusedAt + AircraftMemory.RetryBackoffSeconds;
        Assert.Equal(StretchServed.Nothing, At(refusedAt, Staffed));
        Assert.Equal(StretchServed.Nothing, At(again - 0.5, Staffed));

        Assert.Equal(new StretchServed(null, Requested, null), At(again, Staffed));
        Local(again + Pacing.ThinkMaxSeconds);
        Assert.NotNull(At(again + Pacing.ThinkMaxSeconds, Staffed).Issued);
    }

    [Fact]
    public void ReleaseThatNeverShows_IsAskedForAgainAfterItsDeadline()
    {
        Ask();
        Local(Answered);
        Report(At(Answered, Staffed).Issued!, ReportKind.Carried);

        Assert.Equal(StretchServed.Nothing, At(Answered + Window, Staffed));
        Assert.Equal(Requested, At(Answered + Window + 1, Staffed).Said);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReleaseAtOneHold_DoesNotSilenceTheNextHold(bool localStaffed)
    {
        StretchAsk first = Staffed with { LocalStaffed = localStaffed };
        StretchAsk next = first with { HoldNode = Hold + 1, Stretch = "East end" };
        At(Seen, first);
        StretchServed atFirst = At(Thought, first);
        if (localStaffed)
        {
            Local(Answered);
            atFirst = At(Answered, first);
        }

        Report(atFirst.Issued!, ReportKind.Carried);

        double beforeTheDeadline = _desk.NowSeconds + RuleBench.GapSeconds;
        Assert.True(beforeTheDeadline < _desk.NowSeconds + Window);
        StretchServed served = At(beforeTheDeadline, next);

        Assert.Equal(localStaffed, served.Said == Requested with { Stretch = "East end" });
        Assert.Equal(!localStaffed, served.Issued?.Instruction == new Instruction.Resume());
        Assert.Equal(localStaffed, _ledger.RequestFor(Aircraft, Hold + 1) is { IsReleased: false });
    }

    [Fact]
    public void AircraftDeletedWhileWaiting_LeavesNoRequest()
    {
        Ask();

        _ledger.Prune(request => request.AircraftId == Aircraft, new HashSet<string>([Ground, Tower], StringComparer.Ordinal));

        Assert.True(_ledger.IsEmpty);
        Assert.Empty(Local(Answered));
    }

    [Fact]
    public void SameHoldAfterAClear_IsAskedForAgain()
    {
        Ask();
        Local(Answered);
        Report(At(Answered, Staffed).Issued!, ReportKind.Carried);
        _ledger.Clear();
        BeginPass(Answered + 1, waiting: false);

        Assert.Equal(StretchServed.Nothing, At(Answered + 2, Staffed));
        Assert.Equal(Requested, At(Answered + 2 + Pacing.ThinkMaxSeconds, Staffed).Said);
    }

    [Fact]
    public void RequestLostToARewind_IsMadeAfresh()
    {
        Ask();
        _ledger.Clear();

        Assert.Equal(new StretchServed(null, Requested, null), At(Answered, Staffed));
    }

    [Fact]
    public void AircraftNoLongerWaiting_LosesItsRequest_AndAnotherPositionsStays()
    {
        Ask();
        _ledger.Request(Assert.Single(_ledger.OpenRequests("SFO")) with { AircraftId = "UAL2", RequestedBy = "GND2" });

        BeginPass(Thought + 1, waiting: false);

        Assert.Equal("UAL2", Assert.Single(_ledger.OpenRequests("SFO")).AircraftId);
    }

    /// <summary>The aircraft 100 ft from its hold with the tower staffed.</summary>
    private static StretchAsk Staffed =>
        new()
        {
            AircraftId = Aircraft,
            FieldId = "SFO",
            HoldNode = Hold,
            DistanceFt = 100,
            Stretch = WestEnd,
            IsBorrowed = true,
            LocalStaffed = true,
        };

    private static StretchSaid Requested => new(CoordinationStep.Requested, Ground, Aircraft, WestEnd);

    /// <summary>Ground has asked for the stretch, at <see cref="Thought"/>.</summary>
    private void Ask()
    {
        At(Seen, Staffed);
        Assert.NotNull(At(Thought, Staffed).Said);
    }

    private IReadOnlyList<StretchSaid> Local(double nowSeconds) => ApproveStretch.Evaluate(Tower, ["SFO"], nowSeconds, _ledger, _checks);

    private void Report(IssuedInstruction issued, ReportKind kind) => _reports = [new InstructionReport(issued.Number, kind, null)];

    private StretchServed At(double nowSeconds, StretchAsk ask)
    {
        BeginPass(nowSeconds, waiting: true);
        return BorrowStretch.Serve(ask, _desk, _ledger, _checks);
    }

    private void BeginPass(double nowSeconds, bool waiting)
    {
        _desk.BeginTick(nowSeconds, Window);
        _desk.Settle(_reports);
        _reports = [];
        BorrowStretch.BeginPass([Aircraft], new HashSet<string>(waiting ? [Aircraft] : [], StringComparer.Ordinal), _desk, _ledger);
    }
}
