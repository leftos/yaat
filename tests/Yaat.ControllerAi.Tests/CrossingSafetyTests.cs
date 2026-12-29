using Xunit;
using Yaat.ControllerAi.Coordination;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// Whether a crossing may be given: an aircraft 600 ft from its bar of runway 28L, alone, and what each other aircraft changes. The
/// other runway is 28R, for which the crosser is cleared for takeoff.
/// </summary>
public class CrossingSafetyTests
{
    private const string Crosser = "CROSSER";
    private const string Other = "OTHER";
    private const double CrosserToBarFt = 600;
    private const int Bar = 10;

    /// <summary>Cleared for takeoff from the crossed runway, ahead of the crosser, with nothing in its way.</summary>
    private static readonly TakeoffHolder Ready = new(
        Other,
        HeldForRelease: false,
        WaitsOnCrosser: false,
        GoesStraightOnto: false,
        CrossingLeft: false,
        ToCrossersBarFt: null
    );

    /// <summary>Crossing the other runway now, and not on the crosser's way.</summary>
    private static readonly Claimant Crossing = new(
        new ClaimRow(
            Other,
            OnGroundAtField: true,
            AcrossBy.Crossing,
            ClearedBarFt: null,
            CrossBeingIssued: false,
            HeldAtCrossingBar: false,
            NextBarFt: null
        ),
        WaitsOnCrosser: false,
        ToCrossersBarFt: null,
        OwnBar: null
    );

    private readonly CrossingLedger _ledger = new();

    [Fact]
    public void NobodyElseThere_IsSafe() => Assert.True(IsSafe(Alone()));

    [Fact]
    public void NoCheck_IsNotSafe() => Assert.False(CrossingSafety.IsSafe(null, _ledger));

    [Fact]
    public void CrosserUnderAHold_IsNotSafe() => Assert.False(IsSafe(Alone() with { CrosserHeld = true }));

    [Fact]
    public void ClosedGate_IsNotSafe()
    {
        var linedUp = new RunwayUser(Other, RunwayUserKind.LinedUp, "28L", 0, 130, 58, false, false, false, false, null, null, null);

        Assert.False(
            IsSafe(
                Alone() with
                {
                    Runway = new RunwayPicture { Id = "28L/10R", Users = [linedUp] },
                }
            )
        );
    }

    [Fact]
    public void AnotherThatCanTakeOffFromTheCrossedRunway_IsNotSafe()
    {
        Assert.False(IsSafe(With(Ready)));
        Assert.False(IsSafe(With(Ready with { AircraftId = "A", HeldForRelease = true }, Ready)));
    }

    [Fact]
    public void TheCrossersOwnTakeoffClearance_DoesNotStopIt() => Assert.True(IsSafe(With(Ready with { AircraftId = Crosser })));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HolderHeldForReleaseOrWaitingOnTheCrosser_LetsItAcross_EvenFromTheRunwaysOwnBar(bool goesStraightOnto)
    {
        TakeoffHolder holder = Ready with { GoesStraightOnto = goesStraightOnto };

        Assert.True(IsSafe(With(holder with { HeldForRelease = true })));
        Assert.True(IsSafe(With(holder with { WaitsOnCrosser = true })));
    }

    [Fact]
    public void HolderWithACrossingLeft_LetsItAcross_UnlessItGoesStraightOntoTheRunway()
    {
        Assert.True(IsSafe(With(Ready with { CrossingLeft = true })));
        Assert.False(IsSafe(With(Ready with { CrossingLeft = true, GoesStraightOnto = true })));
    }

    [Theory]
    [InlineData(600.01, true)]
    [InlineData(600.0, false)]
    [InlineData(599.0, false)]
    [InlineData(null, false)]
    public void HolderFurtherFromTheCrossersBar_LetsItAcross_OneLevelWithItDoesNot(double? holderFt, bool safe) =>
        Assert.Equal(safe, IsSafe(With(Ready with { ToCrossersBarFt = holderFt })));

    [Fact]
    public void HolderBehindTheCrosser_ThatGoesStraightOntoTheRunway_IsNotSafe() =>
        Assert.False(IsSafe(With(Ready with { ToCrossersBarFt = 900, GoesStraightOnto = true })));

    [Fact]
    public void HolderBehindACrosserOfUnknownDistance_IsNotSafe() =>
        Assert.False(IsSafe(With(Ready with { ToCrossersBarFt = 900 }) with { CrosserToBarFt = null }));

    [Fact]
    public void AnotherClaimingTheRunwayTheCrosserWouldTakeOffFrom_IsNotSafe()
    {
        Assert.False(IsSafe(Freeing(Crossing)));
        Assert.True(IsSafe(Freeing(Crossing with { Claim = Crossing.Claim with { AcrossBy = AcrossBy.None } })));
    }

    [Fact]
    public void ClaimedRunwayBehindAFurtherCrossing_IsSafe()
    {
        CrossingCheck check = Freeing(Crossing);

        Assert.True(IsSafe(check with { OtherRunways = [check.OtherRunways[0] with { CrosserHasAnotherCrossingFirst = true }] }));
    }

    [Fact]
    public void SecondOtherRunwayClaimed_IsNotSafe()
    {
        CrossingCheck check = Freeing(Crossing);
        OtherTakeoffRunway unclaimed = check.OtherRunways[0] with { Others = [] };

        Assert.False(IsSafe(check with { OtherRunways = [unclaimed, check.OtherRunways[0]] }));
    }

    [Fact]
    public void TheCrossersOwnClaim_DoesNotStopIt() =>
        Assert.True(IsSafe(Freeing(Crossing with { Claim = Crossing.Claim with { AircraftId = Crosser } })));

    [Fact]
    public void ClaimantWaitingOnTheCrosser_DoesNotStopIt() => Assert.True(IsSafe(Freeing(Crossing with { WaitsOnCrosser = true })));

    [Theory]
    [InlineData(700.0, 701.0, true)]
    [InlineData(700.0, 700.0, false)]
    [InlineData(700.0, 300.0, false)]
    [InlineData(700.0, null, false)]
    [InlineData(600.0, 900.0, false)]
    [InlineData(null, 900.0, false)]
    public void ClaimantBehindTheCrosser_ThatPassesTheCrossersBarBeforeItsOwn_DoesNotStopIt(double? toCrossersBarFt, double? nextBarFt, bool safe) =>
        Assert.Equal(
            safe,
            IsSafe(Freeing(Crossing with { Claim = Crossing.Claim with { NextBarFt = nextBarFt }, ToCrossersBarFt = toCrossersBarFt }))
        );

    [Theory]
    [InlineData(200.0, true, "FRONT", true)]
    [InlineData(200.0, false, "FRONT", false)]
    [InlineData(0.0, true, "FRONT", false)]
    [InlineData(null, true, "FRONT", false)]
    [InlineData(200.0, true, Other, false)]
    [InlineData(200.0, true, null, false)]
    public void ClaimantShortOfItsBar_WithAnotherHoldingThereUncleared_DoesNotStopIt(double? toItFt, bool shortOfIt, string? heldBy, bool safe)
    {
        var ownBar = new OwnBar(toItFt, shortOfIt, heldBy is null ? [] : [heldBy]);

        Assert.Equal(safe, IsSafe(Freeing(Crossing with { OwnBar = ownBar })));
    }

    [Fact]
    public void OneClaimantExcused_AnotherNot_IsNotSafe() =>
        Assert.False(IsSafe(Freeing(Crossing with { Claim = Crossing.Claim with { AircraftId = "A" }, WaitsOnCrosser = true }, Crossing)));

    [Fact]
    public void ApprovalOfAnother_ClosesTheCrossing_FromTheMomentItIsGiven_UntilItIsWithdrawn()
    {
        CrossingCheck check = Freeing(Crossing with { Claim = Crossing.Claim with { OnGroundAtField = false } });
        _ledger.Request(
            new CrossingRequest
            {
                AircraftId = Other,
                BarNode = Bar,
                FieldId = "OAK",
                RunwayEndId = "28R",
                RunwayEnd = "28R",
                At = "B",
                RequestedBy = "GND",
                RequestedAtSeconds = 100,
            }
        );
        Assert.True(IsSafe(check));

        _ledger.Approve(Other, Bar, "TWR", 105);
        Assert.False(IsSafe(check));

        _ledger.WithdrawApproval(Other, Bar);
        Assert.True(IsSafe(check));
    }

    [Theory]
    [InlineData("holders out of order")]
    [InlineData("a holder twice")]
    [InlineData("claimants out of order")]
    [InlineData("holders of a bar out of order")]
    [InlineData("those waiting on the crosser out of order")]
    [InlineData("crosser at an unknown distance")]
    [InlineData("holder at an unknown distance")]
    [InlineData("claimant at an unknown distance")]
    [InlineData("claimant endlessly far from its bar")]
    public void UnsoundCheck_Throws(string why)
    {
        Claimant first = Crossing with { Claim = Crossing.Claim with { AircraftId = "A" } };
        CrossingCheck check = why switch
        {
            "holders out of order" => With(Ready, Ready with { AircraftId = "A" }),
            "a holder twice" => With(Ready, Ready),
            "claimants out of order" => Freeing(Crossing, first),
            "holders of a bar out of order" => Freeing(Crossing with { OwnBar = new OwnBar(1, true, ["B", "A"]) }),
            "those waiting on the crosser out of order" => Alone() with { WaitingOnCrosser = ["B", "A"] },
            "crosser at an unknown distance" => Alone() with { CrosserToBarFt = double.NaN },
            "holder at an unknown distance" => With(Ready with { ToCrossersBarFt = double.NaN }),
            "claimant at an unknown distance" => Freeing(Crossing with { ToCrossersBarFt = double.NaN }),
            "claimant endlessly far from its bar" => Freeing(Crossing with { OwnBar = new OwnBar(double.PositiveInfinity, true, []) }),
            _ => throw new ArgumentOutOfRangeException(nameof(why), why, "Not a case of this test"),
        };

        Assert.Throws<ArgumentException>(() => IsSafe(check));
    }

    private bool IsSafe(CrossingCheck check) => CrossingSafety.IsSafe(check, _ledger);

    private static CrossingCheck Alone() =>
        new()
        {
            Question = new CrossingQuestion(Crosser, 60, [new CrossingBars("28L", 5000, 5100), new CrossingBars("10R", 4900, 5000)]),
            Runway = new RunwayPicture { Id = "28L/10R", Users = [] },
            CrosserHeld = false,
            CrosserToBarFt = CrosserToBarFt,
            Holders = [],
            OtherRunways = [],
            WaitingOnCrosser = [],
        };

    private static CrossingCheck With(params TakeoffHolder[] holders) => Alone() with { Holders = holders };

    private static CrossingCheck Freeing(params Claimant[] others) =>
        Alone() with
        {
            OtherRunways = [new OtherTakeoffRunway(new ClaimRunway("OAK", "28R", "10L"), CrosserHasAnotherCrossingFirst: false, others)],
        };
}
