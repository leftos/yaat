using Xunit;
using Yaat.ControllerAi.Coordination;

namespace Yaat.ControllerAi.Tests;

/// <summary>What stands in the ledger of crossings that positions asked of each other, and in which order it is read.</summary>
public class CrossingLedgerTests
{
    private const string Ground = "GND";
    private const string Tower = "TWR";
    private const string Field = "OAK";
    private const int Bar = 10;

    private static readonly IReadOnlySet<string> BothActive = new HashSet<string>([Ground, Tower], StringComparer.Ordinal);

    private readonly CrossingLedger _ledger = new();

    [Fact]
    public void RepeatedRequest_KeepsItsPlaceAndItsApproval()
    {
        _ledger.Request(Asked("AAL1", 100));
        _ledger.Approve("AAL1", Bar, Tower, 105);

        _ledger.Request(Asked("AAL1", 200) with { RunwayEnd = "10L" });

        CrossingRequest standing = Assert.Single(_ledger.Approvals(Field));
        Assert.Equal(Asked("AAL1", 100) with { ApprovedBy = Tower, ApprovedAtSeconds = 105 }, standing);
    }

    [Fact]
    public void UsedRequest_AskedAgain_StartsOver()
    {
        _ledger.Request(Asked("AAL1", 100));
        _ledger.Approve("AAL1", Bar, Tower, 105);
        _ledger.Use("AAL1", Bar);

        _ledger.Request(Asked("AAL1", 200));

        Assert.Equal(Asked("AAL1", 200), Assert.Single(_ledger.OpenRequests(Field)));
        Assert.Empty(_ledger.Approvals(Field));
    }

    [Fact]
    public void OneAircraft_HasOneRequestPerBar()
    {
        _ledger.Request(Asked("AAL1", 100));
        _ledger.Request(Asked("AAL1", 100) with { BarNode = Bar + 1 });

        _ledger.Approve("AAL1", Bar + 1, Tower, 105);

        Assert.Equal(Bar, Assert.Single(_ledger.OpenRequests(Field)).BarNode);
        Assert.Null(_ledger.ApprovalFor("AAL1", Bar));
        Assert.NotNull(_ledger.ApprovalFor("AAL1", Bar + 1));
    }

    [Fact]
    public void Requests_AreReadByTimeThenIdOrdinal_AtTheirFieldOnly()
    {
        _ledger.Request(Asked("b", 100));
        _ledger.Request(Asked("B", 100));
        _ledger.Request(Asked("A", 200));
        _ledger.Request(Asked("C", 50));
        _ledger.Request(Asked("D", 1) with { FieldId = "SFO" });
        _ledger.Request(Asked("E", 1) with { FieldId = "oak" });

        Assert.Equal(["C", "B", "b", "A"], _ledger.OpenRequests(Field).Select(request => request.AircraftId));
    }

    [Fact]
    public void Approval_IsReadByItsGiver_UntilItIsUsed_AndGoesOnClaiming()
    {
        _ledger.Request(Asked("AAL1", 100));
        _ledger.Approve("AAL1", Bar, Tower, 105);
        Assert.Single(_ledger.UnusedApprovalsBy(Tower));
        Assert.Empty(_ledger.UnusedApprovalsBy(Ground));
        Assert.NotNull(_ledger.ApprovalFor("AAL1", Bar));

        _ledger.Use("AAL1", Bar);

        Assert.Empty(_ledger.UnusedApprovalsBy(Tower));
        Assert.Null(_ledger.ApprovalFor("AAL1", Bar));
        Assert.Single(_ledger.Approvals(Field));
        Assert.True(_ledger.IsRequested("AAL1", Bar));
    }

    [Fact]
    public void Withdrawing_OpensTheRequestAgain_ButNotAUsedOne()
    {
        _ledger.Request(Asked("AAL1", 100));
        _ledger.Request(Asked("UAL2", 101));
        _ledger.Approve("AAL1", Bar, Tower, 105);
        _ledger.Approve("UAL2", Bar, Tower, 105);
        _ledger.Use("UAL2", Bar);

        _ledger.WithdrawApproval("AAL1", Bar);
        _ledger.WithdrawApproval("UAL2", Bar);

        Assert.Equal(Asked("AAL1", 100), Assert.Single(_ledger.OpenRequests(Field)));
        Assert.Equal("UAL2", Assert.Single(_ledger.Approvals(Field)).AircraftId);
    }

    [Fact]
    public void ApprovingWithdrawingOrUsing_WhatWasNeverAsked_AddsNothing()
    {
        _ledger.Approve("AAL1", Bar, Tower, 105);
        _ledger.WithdrawApproval("AAL1", Bar);
        _ledger.Use("AAL1", Bar);

        Assert.True(_ledger.IsEmpty);
        Assert.False(_ledger.IsRequested("AAL1", Bar));
    }

    [Fact]
    public void KeepRequests_DropsThePositionsOwnThatItNoLongerAsks()
    {
        _ledger.Request(Asked("AAL1", 100));
        _ledger.Request(Asked("UAL2", 101));
        _ledger.Request(Asked("SWA3", 102) with { RequestedBy = "OTHER_GND" });

        _ledger.KeepRequests(Ground, new HashSet<string>(["UAL2"], StringComparer.Ordinal));

        Assert.Equal(["UAL2", "SWA3"], _ledger.OpenRequests(Field).Select(request => request.AircraftId));
    }

    [Fact]
    public void Prune_DropsWhatTheHostSaysIsOver_AndWhatAnInactivePositionAsked()
    {
        _ledger.Request(Asked("AAL1", 100));
        _ledger.Request(Asked("UAL2", 101));
        _ledger.Request(Asked("SWA3", 102) with { RequestedBy = "CLOSED" });

        _ledger.Prune(request => request.AircraftId == "AAL1", BothActive);

        Assert.Equal("UAL2", Assert.Single(_ledger.OpenRequests(Field)).AircraftId);
    }

    [Fact]
    public void Prune_OpensTheUnusedApprovalsOfAnInactivePosition_AndKeepsItsUsedOnes()
    {
        _ledger.Request(Asked("AAL1", 100));
        _ledger.Request(Asked("UAL2", 101));
        _ledger.Approve("AAL1", Bar, Tower, 105);
        _ledger.Approve("UAL2", Bar, Tower, 105);
        _ledger.Use("UAL2", Bar);

        _ledger.Prune(_ => false, new HashSet<string>([Ground], StringComparer.Ordinal));

        Assert.Equal(Asked("AAL1", 100), Assert.Single(_ledger.OpenRequests(Field)));
        Assert.Equal("UAL2", Assert.Single(_ledger.Approvals(Field)).AircraftId);
    }

    [Fact]
    public void Clear_DropsAll()
    {
        _ledger.Request(Asked("AAL1", 100));

        _ledger.Clear();

        Assert.True(_ledger.IsEmpty);
    }

    private static CrossingRequest Asked(string aircraftId, double atSeconds) =>
        new()
        {
            AircraftId = aircraftId,
            BarNode = Bar,
            FieldId = Field,
            RunwayEndId = "28R",
            RunwayEnd = "28R",
            At = "B",
            RequestedBy = Ground,
            RequestedAtSeconds = atSeconds,
        };
}
