using Xunit;
using Yaat.ControllerAi.Coordination;

namespace Yaat.ControllerAi.Tests;

/// <summary>What the ledger of borrowed stretches keeps, in which order it is read, and what drops a request.</summary>
public class StretchLedgerTests
{
    private const string Ground = "GND";
    private const string Tower = "TWR";
    private const int Hold = 10;

    private readonly StretchLedger _ledger = new();

    [Fact]
    public void RepeatedRequest_KeepsItsPlaceInLine_AndTakesTheNewTime()
    {
        Ask("B", 10);
        Ask("A", 20);
        Ask("B", 130);

        Assert.Equal(["B", "A"], Open("SFO"));
        StretchRequest repeated = _ledger.RequestFor("B", Hold)!;
        Assert.Equal((10.0, 130.0), (repeated.RequestedAtSeconds, repeated.LastAskedAtSeconds));
    }

    [Fact]
    public void OpenRequests_AreReadByTimeThenIdThenHold_AtOneField()
    {
        Ask("B", 10);
        Ask("A", 10);
        Ask("C", 5);
        _ledger.Request(Of("A", 10) with { HoldNode = Hold - 1 });
        _ledger.Request(Of("D", 1) with { FieldId = "OAK" });

        Assert.Equal(
            [("C", Hold), ("A", Hold - 1), ("A", Hold), ("B", Hold)],
            _ledger.OpenRequests("SFO").Select(open => (open.AircraftId, open.HoldNode))
        );
        Assert.Equal(["D"], Open("OAK"));
    }

    [Fact]
    public void Approval_IsUsedByOneRelease_AndTheNextRequestStartsOver()
    {
        Ask("A", 10);
        _ledger.Approve("A", Hold, Tower, 15);

        StretchRequest approval = _ledger.ApprovalFor("A", Hold)!;
        Assert.Equal((Tower, 15.0), (approval.ApprovedBy, approval.ApprovedAtSeconds));
        Assert.Empty(Open("SFO"));

        _ledger.MarkReleased("A", Hold);
        Assert.Null(_ledger.ApprovalFor("A", Hold));
        Assert.Empty(_ledger.UnusedApprovalsBy(Tower));

        Ask("A", 40);
        Assert.Equal(Of("A", 40), Assert.Single(_ledger.OpenRequests("SFO")));
    }

    [Fact]
    public void WithdrawnApproval_LeavesTheRequestOpen_ButNotOnceUsed()
    {
        Ask("A", 10);
        Ask("B", 20);
        _ledger.Approve("A", Hold, Tower, 25);
        _ledger.Approve("B", Hold, Tower, 25);
        _ledger.MarkReleased("B", Hold);

        _ledger.WithdrawApproval("A", Hold);
        _ledger.WithdrawApproval("B", Hold);

        Assert.Equal(Of("A", 10), Assert.Single(_ledger.OpenRequests("SFO")));
        Assert.Equal(Tower, _ledger.RequestFor("B", Hold)!.ApprovedBy);
    }

    [Fact]
    public void Prune_DropsWhatIsOver_AndTheRequestsOfAnAskerNotAtWork()
    {
        Ask("A", 10);
        Ask("B", 20);
        _ledger.Request(Of("C", 30) with { RequestedBy = "GND2" });

        _ledger.Prune(request => request.AircraftId == "A", new HashSet<string>([Ground, Tower], StringComparer.Ordinal));

        Assert.Equal(["B"], Open("SFO"));
    }

    [Fact]
    public void Prune_TakesBackTheUnusedApprovalOfAPositionNotAtWork()
    {
        Ask("A", 10);
        _ledger.Approve("A", Hold, Tower, 15);

        _ledger.Prune(_ => false, new HashSet<string>([Ground], StringComparer.Ordinal));

        Assert.Equal(["A"], Open("SFO"));
    }

    [Fact]
    public void AnswersToARequestThatDoesNotStand_ChangeNothing()
    {
        _ledger.Approve("A", Hold, Tower, 15);
        _ledger.WithdrawApproval("A", Hold);
        _ledger.MarkReleased("A", Hold);

        Assert.True(_ledger.IsEmpty);
    }

    [Fact]
    public void Clear_DropsEverything()
    {
        Ask("A", 10);
        Assert.False(_ledger.IsEmpty);

        _ledger.Clear();

        Assert.True(_ledger.IsEmpty);
    }

    private void Ask(string aircraftId, double atSeconds) => _ledger.Request(Of(aircraftId, atSeconds));

    private IEnumerable<string> Open(string fieldId) => _ledger.OpenRequests(fieldId).Select(open => open.AircraftId);

    private static StretchRequest Of(string aircraftId, double atSeconds) =>
        new()
        {
            AircraftId = aircraftId,
            HoldNode = Hold,
            FieldId = "SFO",
            Stretch = "West end",
            RequestedBy = Ground,
            RequestedAtSeconds = atSeconds,
            LastAskedAtSeconds = atSeconds,
        };
}
