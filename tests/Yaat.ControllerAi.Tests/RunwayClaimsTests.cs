using Xunit;
using Yaat.ControllerAi.Coordination;

namespace Yaat.ControllerAi.Tests;

/// <summary>Which aircraft's crossings claim a runway before anyone is on it: runway 28R of OAK, and what each aircraft is there.</summary>
public class RunwayClaimsTests
{
    private const string Aircraft = "AAL1";
    private const string Ground = "GND";
    private const string Tower = "TWR";
    private const int Bar = 10;

    private static readonly ClaimRunway Runway = new("OAK", "28R", "10L");

    /// <summary>Taxiing at the field with no clearance to cross, its next bar of the runway near.</summary>
    private static readonly ClaimRow Uncleared = new(
        Aircraft,
        OnGroundAtField: true,
        AcrossBy.None,
        ClearedBarFt: null,
        CrossBeingIssued: false,
        HeldAtCrossingBar: false,
        NextBarFt: 100
    );

    private readonly CrossingLedger _ledger = new();

    [Fact]
    public void AircraftWithNoClearanceToCross_ClaimsNothing()
    {
        Assert.False(Claims(Uncleared));
        Assert.False(Claims(Uncleared with { HeldAtCrossingBar = true }));
        Assert.False(Claims(Uncleared with { NextBarFt = null }));
    }

    [Theory]
    [InlineData(AcrossBy.Crossing)]
    [InlineData(AcrossBy.ReleasedAtItsBar)]
    public void AircraftCrossingOrReleasedAtItsBar_Claims_HoweverFarItsNextBarIs(AcrossBy by) =>
        Assert.True(Claims(Uncleared with { AcrossBy = by, NextBarFt = 5000 }));

    [Theory]
    [InlineData(500.0, true)]
    [InlineData(500.01, false)]
    [InlineData(null, false)]
    public void ClearedBar_ClaimsWithin500Ft(double? clearedBarFt, bool claims) =>
        Assert.Equal(claims, Claims(Uncleared with { ClearedBarFt = clearedBarFt }));

    [Theory]
    [InlineData(500.0, true)]
    [InlineData(500.01, false)]
    [InlineData(null, true)]
    public void FollowerClearedAcross_ClaimsWithin500FtOfItsNextBar_OrWithNoneToMeasureTo(double? nextBarFt, bool claims) =>
        Assert.Equal(claims, Claims(Uncleared with { AcrossBy = AcrossBy.Follow, NextBarFt = nextBarFt }));

    [Fact]
    public void FollowerClearedAcross_FarFromItsNextBar_IsNotJudgedByAClearedBarOfItsRoute() =>
        Assert.False(Claims(Uncleared with { AcrossBy = AcrossBy.Follow, NextBarFt = 501, ClearedBarFt = 0 }));

    [Theory]
    [InlineData(500.0, true)]
    [InlineData(500.01, false)]
    [InlineData(null, true)]
    public void CrossingStillInThePilotsReaction_ClaimsWithin500Ft_OrWithNoBarToMeasureTo(double? nextBarFt, bool claims) =>
        Assert.Equal(claims, Claims(Uncleared with { CrossBeingIssued = true, NextBarFt = nextBarFt }));

    [Fact]
    public void CrossingStillInThePilotsReaction_HeldAtTheBar_Claims_HoweverFarTheNextBarIs() =>
        Assert.True(Claims(Uncleared with { CrossBeingIssued = true, HeldAtCrossingBar = true, NextBarFt = 5000 }));

    [Fact]
    public void AircraftNotOnTheGroundAtTheField_ClaimsByNoStateOfItsOwn()
    {
        ClaimRow elsewhere = Uncleared with { OnGroundAtField = false };

        Assert.False(Claims(elsewhere with { AcrossBy = AcrossBy.Crossing }));
        Assert.False(Claims(elsewhere with { ClearedBarFt = 0 }));
        Assert.False(Claims(elsewhere with { CrossBeingIssued = true }));
    }

    [Fact]
    public void Approval_ClaimsForAnAircraftNotAtTheField_UntilItIsWithdrawn()
    {
        ClaimRow elsewhere = Uncleared with { OnGroundAtField = false };
        Ask("OAK", "28R");
        Assert.False(Claims(elsewhere));

        _ledger.Approve(Aircraft, Bar, Tower, 105);
        Assert.True(Claims(elsewhere));

        _ledger.WithdrawApproval(Aircraft, Bar);
        Assert.False(Claims(elsewhere));
    }

    [Fact]
    public void UsedApproval_GoesOnClaiming()
    {
        Ask("OAK", "28R");
        _ledger.Approve(Aircraft, Bar, Tower, 105);
        _ledger.Use(Aircraft, Bar);

        Assert.True(Claims(Uncleared));
    }

    [Theory]
    [InlineData("OAK", "10L", true)]
    [InlineData("OAK", "28L", false)]
    [InlineData("SFO", "28R", false)]
    public void Approval_ClaimsTheRunwayItNamesByEitherEnd_AtItsFieldOnly(string field, string end, bool claims)
    {
        Ask(field, end);
        _ledger.Approve(Aircraft, Bar, Tower, 105);

        Assert.Equal(claims, Claims(Uncleared));
    }

    [Fact]
    public void Approval_ForAnAircraftThatIsNotThere_NamesNobody()
    {
        Ask("OAK", "28R");
        _ledger.Approve(Aircraft, Bar, Tower, 105);

        Assert.Empty(RunwayClaims.Of(Runway, [Uncleared with { AircraftId = "UAL2" }], _ledger));
    }

    [Fact]
    public void Claimants_AreNamedInIdOrder()
    {
        ClaimRow crossing = Uncleared with { AcrossBy = AcrossBy.Crossing };

        Assert.Equal(
            ["B", "a"],
            RunwayClaims.Of(
                Runway,
                [crossing with { AircraftId = "B" }, Uncleared with { AircraftId = "C" }, crossing with { AircraftId = "a" }],
                _ledger
            )
        );
    }

    [Fact]
    public void UnsoundRows_Throw()
    {
        Assert.Throws<ArgumentException>(() => RunwayClaims.Of(Runway, [Uncleared with { AircraftId = "B" }, Uncleared], _ledger));
        Assert.Throws<ArgumentException>(() => Claims(Uncleared with { NextBarFt = double.NaN }));
        Assert.Throws<ArgumentException>(() => Claims(Uncleared with { ClearedBarFt = double.PositiveInfinity }));
    }

    private bool Claims(ClaimRow row) => RunwayClaims.Of(Runway, [row], _ledger).Count > 0;

    private void Ask(string fieldId, string end) =>
        _ledger.Request(
            new CrossingRequest
            {
                AircraftId = Aircraft,
                BarNode = Bar,
                FieldId = fieldId,
                RunwayEndId = end,
                RunwayEnd = "as said",
                At = "B",
                RequestedBy = Ground,
                RequestedAtSeconds = 100,
            }
        );
}
