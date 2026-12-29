using Xunit;
using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Desks;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Rules;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// How a tower answers the crossings asked of it: when, in which order, and what one answer does to the next. Every aircraft asks to
/// cross at bar 10; whether its crossing is safe is given for each.
/// </summary>
public class ApproveCrossingTests
{
    private const string Tower = "TWR";
    private const int Bar = 10;

    /// <summary>Long after every request of a test, so that each is thought over.</summary>
    private const double LongAfter = 1000;

    private readonly CrossingLedger _ledger = new();
    private readonly FakeChecks _checks = new();

    [Fact]
    public void Request_IsApprovedTheMomentItsThinkTimeIsOver_AndNotBefore()
    {
        Ask("A", 100, Safe("A"));
        double thought = 100 + Pacing.ThinkSeconds("A", ApproveCrossing.RuleName);

        Assert.Empty(Evaluate(Math.BitDecrement(thought), "OAK"));
        Assert.Equal([Said(CoordinationStep.Approved, "A")], Evaluate(thought, "OAK"));

        CrossingRequest approval = _ledger.ApprovalFor("A", Bar)!;
        Assert.Equal((Tower, thought), (approval.ApprovedBy, approval.ApprovedAtSeconds));
    }

    [Fact]
    public void Requests_AreAnsweredFieldByFieldInThePositionsOrder_ThenByTimeAndId()
    {
        Ask("B", 10, Safe("B"));
        Ask("A", 10, Safe("A"));
        Ask("C", 5, Safe("C"));
        AskAt("SFO", "D", 50, Safe("D"));
        AskAt("SJC", "E", 1, Safe("E"));

        Assert.Equal(["D", "C", "A", "B"], Evaluate(LongAfter, "SFO", "OAK").Select(said => said.AircraftId));
        Assert.True(Stands("E", approved: false));
    }

    [Fact]
    public void UnsafeRequest_IsLeftOpenWithoutAWord()
    {
        Ask("A", 10, Unsafe("A"));

        Assert.Empty(Evaluate(LongAfter, "OAK"));
        Assert.True(Stands("A", approved: false));
    }

    [Fact]
    public void Approval_ClosesTheNextRequestOfTheSamePass()
    {
        Ask("A", 10, Safe("A"));
        Ask("B", 20, SafeUnlessApproved("B", "A"));

        Assert.Equal([Said(CoordinationStep.Approved, "A")], Evaluate(LongAfter, "OAK"));
        Assert.True(Stands("B", approved: false));
    }

    [Fact]
    public void UnsafeApproval_IsWithdrawnBeforeTheRequestsAreAnswered()
    {
        AskApproved("A", 10, Unsafe("A"));
        Ask("B", 20, SafeUnlessApproved("B", "A"));

        Assert.Equal([Said(CoordinationStep.Withdrawn, "A"), Said(CoordinationStep.Approved, "B")], Evaluate(LongAfter, "OAK"));
        Assert.True(Stands("A", approved: false));
    }

    [Fact]
    public void ApprovalMadeUnsafeByAnother_IsWithdrawnInTheSamePass()
    {
        AskApproved("A", 10, SafeUnlessApproved("A", "B"));
        Ask("B", 20, Safe("B"));

        Assert.Equal([Said(CoordinationStep.Approved, "B"), Said(CoordinationStep.Withdrawn, "A")], Evaluate(LongAfter, "OAK"));
        Assert.True(Stands("A", approved: false));
    }

    [Fact]
    public void OneWithdrawal_SavesALaterApproval()
    {
        AskApproved("A", 10, Unsafe("A"));
        AskApproved("B", 20, SafeUnlessApproved("B", "A"));

        Assert.Equal([Said(CoordinationStep.Withdrawn, "A")], Evaluate(LongAfter, "OAK"));
        Assert.True(Stands("B", approved: true));
    }

    [Fact]
    public void AircraftThatIsNotThere_GetsNoAnswer()
    {
        Ask("A", 10, Safe("A"));
        AskApproved("B", 20, Safe("B"));
        _checks.ByAircraft.Clear();

        Assert.Empty(Evaluate(LongAfter, "OAK"));
        Assert.True(Stands("A", approved: false));
        Assert.True(Stands("B", approved: true));
    }

    [Fact]
    public void CrossingWithNoUnclearedBarAhead_IsNotApproved_AndItsApprovalIsWithdrawn()
    {
        Ask("A", 10, null);
        AskApproved("B", 20, null);

        Assert.Equal([Said(CoordinationStep.Withdrawn, "B")], Evaluate(LongAfter, "OAK"));
        Assert.True(Stands("A", approved: false));
        Assert.True(Stands("B", approved: false));
    }

    private IReadOnlyList<CoordinationSaid> Evaluate(double nowSeconds, params string[] fieldIds) =>
        ApproveCrossing.Evaluate(Tower, fieldIds, nowSeconds, _ledger, _checks);

    private bool Stands(string aircraftId, bool approved) =>
        _ledger.IsRequested(aircraftId, Bar) && ((_ledger.ApprovalFor(aircraftId, Bar) is not null) == approved);

    private void AskApproved(string aircraftId, double atSeconds, CrossingCheck? check)
    {
        Ask(aircraftId, atSeconds, check);
        _ledger.Approve(aircraftId, Bar, Tower, atSeconds);
    }

    private void Ask(string aircraftId, double atSeconds, CrossingCheck? check) => AskAt("OAK", aircraftId, atSeconds, check);

    private void AskAt(string fieldId, string aircraftId, double atSeconds, CrossingCheck? check)
    {
        _checks.ByAircraft[aircraftId] = check;
        _ledger.Request(
            new CrossingRequest
            {
                AircraftId = aircraftId,
                BarNode = Bar,
                FieldId = fieldId,
                RunwayEndId = "28R",
                RunwayEnd = "28R",
                At = "B",
                RequestedBy = "GND",
                RequestedAtSeconds = atSeconds,
            }
        );
    }

    private static CoordinationSaid Said(CoordinationStep step, string aircraftId) => new(step, Tower, aircraftId, "28R", "B");

    private static CrossingCheck Safe(string aircraftId) =>
        new()
        {
            Question = new CrossingQuestion(aircraftId, 60, []),
            Runway = new RunwayPicture { Id = "28R/10L", Users = [] },
            CrosserHeld = false,
            CrosserToBarFt = 0,
            Holders = [],
            OtherRunways = [],
        };

    private static CrossingCheck Unsafe(string aircraftId) => Safe(aircraftId) with { CrosserHeld = true };

    /// <summary>Safe until the other's crossing is approved: that claims a runway this one could take off from.</summary>
    private static CrossingCheck SafeUnlessApproved(string aircraftId, string other)
    {
        var elsewhere = new ClaimRow(other, OnGroundAtField: false, AcrossBy.None, null, CrossBeingIssued: false, HeldAtCrossingBar: false, null);
        var claimant = new Claimant(elsewhere, WaitsOnCrosser: false, ToCrossersBarFt: null, OwnBar: null);
        return Safe(aircraftId) with
        {
            OtherRunways = [new OtherTakeoffRunway(new ClaimRunway("OAK", "28R", "10L"), CrosserHasAnotherCrossingFirst: false, [claimant])],
        };
    }

    private sealed class FakeChecks : ICrossingChecks
    {
        /// <summary>The aircraft that are there, each with its check; null when it has no uncleared bar ahead.</summary>
        public Dictionary<string, CrossingCheck?> ByAircraft { get; } = new(StringComparer.Ordinal);

        public bool IsThere(string aircraftId) => ByAircraft.ContainsKey(aircraftId);

        public CrossingCheck? CheckOf(string aircraftId, int barNode) => ByAircraft.GetValueOrDefault(aircraftId);
    }
}
