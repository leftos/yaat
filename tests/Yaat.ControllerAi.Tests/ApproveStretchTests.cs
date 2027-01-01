using Xunit;
using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Rules;

namespace Yaat.ControllerAi.Tests;

/// <summary>How the tower answers the requests for a stretch of its own: when, in which order, and what it takes back.</summary>
public class ApproveStretchTests
{
    private const string Tower = "TWR";
    private const string Ground = "GND";
    private const string WestEnd = "West end";
    private const int Hold = 10;

    /// <summary>Long after every request of a test, so that each is thought over.</summary>
    private const double LongAfter = 1000;

    private readonly StretchLedger _ledger = new();
    private readonly StretchesGiven _checks = new();

    [Fact]
    public void NoDepartureInTheWay_IsApprovedTheMomentTheThinkTimeIsOver_AndNotBefore()
    {
        Ask("A", 100);
        double thought = ThoughtOver("A", 100);

        Assert.Empty(Evaluate(Math.BitDecrement(thought)));
        Assert.Equal([Said(CoordinationStep.Approved, "A")], Evaluate(thought));
        Assert.Equal(thought, _ledger.ApprovalFor("A", Hold)!.ApprovedAtSeconds);
    }

    [Theory]
    [InlineData(StretchBlockCause.ClearedForTakeoff)]
    [InlineData(StretchBlockCause.Rolling)]
    [InlineData(StretchBlockCause.AirborneShort)]
    public void DepartureInTheWay_LeavesTheRequestOpenWithoutAWord_UntilItIsPast(StretchBlockCause cause)
    {
        Ask("A", 10);
        Block(cause);

        Assert.Empty(Evaluate(LongAfter));
        Assert.Single(_ledger.OpenRequests("SFO"));

        _checks.Blocks.Clear();
        Assert.Equal([Said(CoordinationStep.Approved, "A")], Evaluate(LongAfter + 1));
    }

    /// <summary>One at a time: the next waits until the one before it has been released.</summary>
    [Fact]
    public void WaitingAircraft_AreAnsweredInTheOrderTheyAsked()
    {
        Ask("A", 20);
        Ask("B", 10);

        Assert.Equal([Said(CoordinationStep.Approved, "B")], Evaluate(LongAfter));
        Assert.Empty(Evaluate(LongAfter + 1));

        _ledger.MarkReleased("B", Hold);
        Assert.Equal([Said(CoordinationStep.Approved, "A")], Evaluate(LongAfter + 2));
    }

    /// <summary>An approved aircraft that is held loses its approval with one line, keeps its place, and holds up nobody meanwhile.</summary>
    [Fact]
    public void ApprovedAircraftThatIsHeld_LosesItsApproval_AndHoldsUpNobody()
    {
        Ask("A", 10);
        Ask("B", 20);
        Evaluate(LongAfter);
        StretchRequest asked = Of("A", 10);
        _checks.Kept.Add("A");

        Assert.Equal([Said(CoordinationStep.Withdrawn, "A"), Said(CoordinationStep.Approved, "B")], Evaluate(LongAfter + 1));
        Assert.Empty(Evaluate(LongAfter + 2));
        StretchRequest open = Assert.Single(_ledger.OpenRequests("SFO"));
        Assert.Equal(("A", asked.RequestedAtSeconds, asked.LastAskedAtSeconds), (open.AircraftId, open.RequestedAtSeconds, open.LastAskedAtSeconds));
    }

    /// <summary>A stall that comes and goes draws one line, and the approval comes again after a whole think time free.</summary>
    [Fact]
    public void AircraftStoppedOffAndOn_IsApprovedAgainOnlyAfterAThinkTimeFree()
    {
        Ask("A", 10);
        Evaluate(LongAfter);
        double lastStopped = LongAfter + 4;
        List<StretchSaid> said = [];
        for (double now = LongAfter + 1; now <= lastStopped; now++)
        {
            _checks.Kept.Clear();
            said.AddRange(Evaluate(now - 0.5));
            _checks.Kept.Add("A");
            said.AddRange(Evaluate(now));
        }

        Assert.Equal([Said(CoordinationStep.Withdrawn, "A")], said);

        _checks.Kept.Clear();
        Assert.Empty(Evaluate(Math.BitDecrement(ThoughtOver("A", lastStopped))));
        Assert.Equal([Said(CoordinationStep.Approved, "A")], Evaluate(ThoughtOver("A", lastStopped)));
    }

    [Fact]
    public void NewerRequestThoughtOverFirst_WaitsForTheOlderOne()
    {
        string[] byThinkTime =
        [
            .. Enumerable.Range(1, 20).Select(number => $"C{number}").OrderBy(id => Pacing.ThinkSeconds(id, ApproveStretch.RuleName)),
        ];
        string quick = byThinkTime[0];
        string slow = byThinkTime[^1];
        Ask(slow, 10);
        Ask(quick, 10.5);
        Assert.True(ThoughtOver(quick, 10.5) < ThoughtOver(slow, 10));

        Assert.Empty(Evaluate(ThoughtOver(quick, 10.5)));
        Assert.Equal([slow], Evaluate(ThoughtOver(slow, 10)).Select(said => said.AircraftId));

        _ledger.MarkReleased(slow, Hold);
        Assert.Equal([quick], Evaluate(ThoughtOver(slow, 10)).Select(said => said.AircraftId));
    }

    [Fact]
    public void OneBlockedStretch_HoldsUpNoOther()
    {
        Ask("A", 10);
        _ledger.Request(Of("B", 20) with { Stretch = "East end" });
        Block(StretchBlockCause.Rolling);

        Assert.Equal([Said(CoordinationStep.Approved, "B") with { Stretch = "East end" }], Evaluate(LongAfter));
    }

    [Fact]
    public void AircraftThatIsGone_GetsNoAnswer_AndHoldsUpNobody()
    {
        Ask("A", 10);
        Ask("B", 20);
        _checks.Gone.Add("A");

        Assert.Equal([Said(CoordinationStep.Approved, "B")], Evaluate(LongAfter));
    }

    [Fact]
    public void UnusedApproval_IsTakenBackWhenUnsafe_AndAUsedOneIsNot()
    {
        Ask("A", 10);
        Ask("B", 20);
        Evaluate(LongAfter);
        _ledger.MarkReleased("B", Hold);
        Block(StretchBlockCause.ClearedForTakeoff);

        Assert.Equal([Said(CoordinationStep.Withdrawn, "A")], Evaluate(LongAfter + 1));
        Assert.Equal("A", Assert.Single(_ledger.OpenRequests("SFO")).AircraftId);
    }

    [Fact]
    public void Conductor_AnswersTheStretches_BetweenTheCrossingsAndTheHandoffs()
    {
        Ask("A", 10);
        List<string> rules = [];
        List<StretchSaid> said = [];
        var desk = new Desk(Tower, new Pacing(1, Tower), new InstructionNumbers(), new AircraftMemories());
        desk.BeginTick(LongAfter, Desk.EffectGraceSeconds);
        var tick = new LocalTick(
            Tower,
            ["SFO"],
            LongAfter,
            new CrossingLedger(),
            new NoCrossings(),
            new LocalStretches(_ledger, _checks, said.Add),
            () => Pictures.Traffic(LongAfter, [Pictures.Tower(Tower, "SFO")], []),
            rules.Add
        );

        Assert.Empty(new LocalConductor().Evaluate(tick, desk));

        Assert.Equal([Said(CoordinationStep.Approved, "A")], said);
        Assert.Equal(["approve-crossing", "approve-stretch", "hand-to-departure"], rules);
    }

    private static double ThoughtOver(string aircraftId, double askedAtSeconds) =>
        askedAtSeconds + Pacing.ThinkSeconds(aircraftId, ApproveStretch.RuleName);

    private void Block(StretchBlockCause cause) => _checks.Blocks[WestEnd] = new StretchBlock(cause, "UAL1");

    private void Ask(string aircraftId, double atSeconds) => _ledger.Request(Of(aircraftId, atSeconds));

    private IReadOnlyList<StretchSaid> Evaluate(double nowSeconds) => ApproveStretch.Evaluate(Tower, ["SFO"], nowSeconds, _ledger, _checks);

    private static StretchSaid Said(CoordinationStep step, string aircraftId) => new(step, Tower, aircraftId, WestEnd);

    private static StretchRequest Of(string aircraftId, double atSeconds) =>
        new()
        {
            AircraftId = aircraftId,
            HoldNode = Hold,
            FieldId = "SFO",
            Stretch = WestEnd,
            RequestedBy = Ground,
            RequestedAtSeconds = atSeconds,
            LastAskedAtSeconds = atSeconds,
        };

    private sealed class NoCrossings : ICrossingChecks
    {
        public bool IsThere(string aircraftId) => false;

        public CrossingCheck? CheckOf(string aircraftId, int barNode) => null;
    }
}
