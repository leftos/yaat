using System.Globalization;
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
    private const string Ground = "GND";
    private const int Bar = 10;

    /// <summary>Long after every request of a test, so that each is thought over.</summary>
    private const double LongAfter = 1000;

    private const int HalfAnHour = 1800;

    /// <summary>More newer requests than half an hour lets past, "C02" first; they ask in this order.</summary>
    private static readonly string[] Queue =
    [
        .. Enumerable.Range(2, 20).Select(number => string.Create(CultureInfo.InvariantCulture, $"C{number:D2}")),
    ];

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
        AskApproved("A", 30, SafeUnlessApproved("A", "B"));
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

    [Fact]
    public void DepartureRefusedOnlyByAClaim_IsServedBeforeANewerRequestForTheRunwayItTakesOffFrom()
    {
        AskCrossing("OAK", "H", 10, "28L", Departing(Claiming("C1"), NotYetClaiming("C2")));
        Ask("C2", 20, Safe("C2"));

        Assert.Empty(Evaluate(LongAfter, "OAK"));
        Assert.True(Stands("H", approved: false));
        Assert.True(Stands("C2", approved: false));

        _checks.ByAircraft["H"] = Departing(NotYetClaiming("C2"));

        Assert.Equal([Said(CoordinationStep.Approved, "H", "28L")], Evaluate(LongAfter, "OAK"));
        Assert.True(Stands("C2", approved: false));

        _ledger.Use("H", Bar);

        Assert.Equal([Said(CoordinationStep.Approved, "C2")], Evaluate(LongAfter, "OAK"));
    }

    public enum Older
    {
        SafeButForAnothersClaim,
        SafeNow,
        ApprovedAndNotUsed,
        UsedAndStillToTakeOff,
        UsedAndGonePast,
        Held,
        AnotherMayTakeOffFromItsCrossedRunway,
        HasNoUnclearedBarAhead,
        HasAThirdRunwayToCrossFirst,
        HasNoTakeoffClearance,
        TheNewerWaitsOnIt,
        ItWaitsOnTheNewer,
        ItIsBehindTheNewerToItsBar,
        ItIsHeldForRelease,
        AClaimantAgainstItWaitsOnTheNewer,
        OneThatDoesNotClaimWaitsOnTheNewer,
        TheNewerIsQueuedBehindIt,
        TheNewerIsStuckBehindAnother,
        AskedAfterTheNewer,
        AtAnotherField,
    }

    [Theory]
    [InlineData(Older.SafeButForAnothersClaim, false)]
    [InlineData(Older.SafeNow, false)]
    [InlineData(Older.ApprovedAndNotUsed, false)]
    [InlineData(Older.UsedAndStillToTakeOff, false)]
    [InlineData(Older.UsedAndGonePast, true)]
    [InlineData(Older.Held, true)]
    [InlineData(Older.AnotherMayTakeOffFromItsCrossedRunway, true)]
    [InlineData(Older.HasNoUnclearedBarAhead, true)]
    [InlineData(Older.HasAThirdRunwayToCrossFirst, true)]
    [InlineData(Older.HasNoTakeoffClearance, true)]
    [InlineData(Older.TheNewerWaitsOnIt, true)]
    [InlineData(Older.ItWaitsOnTheNewer, true)]
    [InlineData(Older.ItIsBehindTheNewerToItsBar, true)]
    [InlineData(Older.ItIsHeldForRelease, true)]
    [InlineData(Older.AClaimantAgainstItWaitsOnTheNewer, true)]
    [InlineData(Older.OneThatDoesNotClaimWaitsOnTheNewer, false)]
    [InlineData(Older.TheNewerIsQueuedBehindIt, true)]
    [InlineData(Older.TheNewerIsStuckBehindAnother, true)]
    [InlineData(Older.AskedAfterTheNewer, true)]
    [InlineData(Older.AtAnotherField, true)]
    public void NewerRequestForTheRunwayADepartureTakesOffFrom_IsApprovedOnlyIfItWouldNotHoldTheDepartureUp(Older older, bool approved)
    {
        string field = older == Older.AtAnotherField ? "SFO" : "OAK";
        double asked = older == Older.AskedAfterTheNewer ? 30 : 10;
        AskCrossing(field, "H", asked, "28L", CheckOfTheDeparture(older));
        Ask("C2", 20, CheckOfTheNewer(older));
        if (older is Older.ApprovedAndNotUsed or Older.UsedAndStillToTakeOff or Older.UsedAndGonePast)
        {
            _ledger.Approve("H", Bar, Tower, asked);
        }

        if (older is Older.UsedAndStillToTakeOff or Older.UsedAndGonePast)
        {
            _ledger.Use("H", Bar);
        }

        Evaluate(LongAfter, "OAK");

        Assert.True(Stands("C2", approved));
    }

    [Fact]
    public void ApprovalGivenBeforeTheDepartureBecameSafe_Stands()
    {
        AskCrossing("OAK", "H", 10, "28L", Departing(NotYetClaiming("C2")) with { CrosserHeld = true });
        AskApproved("C2", 20, Safe("C2"));
        _checks.ByAircraft["H"] = Departing(NotYetClaiming("C2"));

        Assert.Empty(Evaluate(LongAfter, "OAK"));
        Assert.True(Stands("C2", approved: true));
        Assert.True(Stands("H", approved: false));
    }

    [Fact]
    public void TwoDepartures_AtEachOthersRunway_TheOlderCrossesFirst()
    {
        AskCrossing("OAK", "H1", 10, "28L", Departing("H1", "28R", "10L", NotYetClaiming("H2")));
        AskCrossing("OAK", "H2", 20, "28R", Departing("H2", "28L", "10R", NotYetClaiming("H1")));

        Assert.Equal([Said(CoordinationStep.Approved, "H1", "28L")], Evaluate(LongAfter, "OAK"));
        Assert.True(Stands("H2", approved: false));
    }

    [Fact]
    public void StreamThatKeepsAnOpenRequestAtAnotherRunway_DoesNotPassTheDepartureOver()
    {
        // C1 claims 28R while stopped behind C0, whose request for 01R is open.
        AskCrossing("OAK", "H", 10, "28L", Departing(Claiming("C1"), NotYetClaiming("C2")));
        AskCrossing("OAK", "C0", 15, "1R", Unsafe("C0") with { WaitingOnCrosser = ["C1"] });
        Ask("C2", 20, Safe("C2"));

        Assert.Empty(Evaluate(LongAfter, "OAK"));
        Assert.Empty(Evaluate(LongAfter + 60, "OAK"));

        _checks.ByAircraft["H"] = Departing(NotYetClaiming("C2"));

        Assert.Equal([Said(CoordinationStep.Approved, "H", "28L")], Evaluate(LongAfter + 61, "OAK"));
        Assert.True(Stands("C2", approved: false));
    }

    [Fact]
    public void CircleThroughTwoDeparturesAndOneTheTakeoffGateHolds_IsBroken_AndAllFiveGetAcross()
    {
        // H1 takes off from 28R and is claimed against by X, which is behind D. The takeoff gate holds D for Z, which no request shows.
        // H2 takes off from 28L, and Z stands between them.
        AskCrossing("OAK", "H1", 10, "28L", Departing("H1", "28R", "10L", NotYetClaiming("D"), NotYetClaiming("H2"), Claiming("X")));
        AskCrossing("OAK", "H2", 20, "28R", Departing("H2", "28L", "10R", NotYetClaiming("Z")));
        AskCrossing("OAK", "Z", 30, "28L", Safe("Z"));

        AssertAllAcrossWithOneBoundedWait();
    }

    [Fact]
    public void CycleThroughTwoDepartures_IsBroken_AndAllFourGetAcross()
    {
        // H1 takes off from 28R and is claimed against by X, which gives way to Z; H2 takes off from 28L; Z stands between them.
        AskCrossing("OAK", "H1", 10, "28L", Departing("H1", "28R", "10L", NotYetClaiming("H2"), Claiming("X")));
        AskCrossing("OAK", "H2", 20, "28R", Departing("H2", "28L", "10R", NotYetClaiming("Z")));
        AskCrossing("OAK", "Z", 30, "28L", Safe("Z") with { WaitingOnCrosser = ["X"] });

        AssertAllAcrossWithOneBoundedWait();
    }

    /// <summary>"H2" goes once "H1" has held it back to the bound, then "Z", and "H1" once the claim on its runway is gone.</summary>
    private void AssertAllAcrossWithOneBoundedWait()
    {
        Assert.Empty(Evaluate(LongAfter, "OAK"));
        Assert.Empty(Evaluate(LongAfter + 119.9, "OAK"));
        Assert.Equal([Said(CoordinationStep.Approved, "H2")], Evaluate(LongAfter + 120, "OAK"));

        _ledger.Use("H2", Bar);
        CrossingCheck between = _checks.ByAircraft["Z"]!;
        _checks.ByAircraft["Z"] = between with { Holders = [Cleared("H2")] };

        Assert.Empty(Evaluate(LongAfter + 130, "OAK"));

        _checks.ByAircraft.Remove("H2");
        _checks.ByAircraft["H1"] = Departing("H1", "28R", "10L", Claiming("X"));
        _checks.ByAircraft["Z"] = between;

        Assert.Equal([Said(CoordinationStep.Approved, "Z", "28L")], Evaluate(LongAfter + 140, "OAK"));

        _ledger.Use("Z", Bar);
        _checks.ByAircraft["H1"] = Departing("H1", "28R", "10L");

        Assert.Equal([Said(CoordinationStep.Approved, "H1", "28L")], Evaluate(LongAfter + 150, "OAK"));
    }

    [Fact]
    public void ClaimThatNeverEnds_LetsOneNewerRequestPastEachTimeTheBoundRunsOut()
    {
        AskCrossing("OAK", "H", 10, "28L", Departing(Claiming("C1"), NotYetClaiming("C2"), NotYetClaiming("C3")));
        Ask("C2", 20, Safe("C2"));
        Ask("C3", 30, Safe("C3"));

        Assert.Empty(Evaluate(LongAfter, "OAK"));
        Assert.Empty(Evaluate(LongAfter + 119.9, "OAK"));
        Assert.Equal([Said(CoordinationStep.Approved, "C2")], Evaluate(LongAfter + 120, "OAK"));
        Assert.Equal(LongAfter + 120, HeldSince("H"));
        Assert.Empty(Evaluate(LongAfter + 239.9, "OAK"));
        Assert.Equal([Said(CoordinationStep.Approved, "C3")], Evaluate(LongAfter + 240, "OAK"));
    }

    [Fact]
    public void ClaimThatEndsInsideTheBound_LetsTheDepartureCross_AndTheNewerStaysBehindIt()
    {
        AskCrossing("OAK", "H", 10, "28L", Departing(Claiming("C1"), NotYetClaiming("C2")));
        Ask("C2", 20, Safe("C2"));

        Assert.Empty(Evaluate(LongAfter, "OAK"));
        Assert.Equal(LongAfter, HeldSince("H"));

        _checks.ByAircraft["H"] = Departing(NotYetClaiming("C2"));

        Assert.Equal([Said(CoordinationStep.Approved, "H", "28L")], Evaluate(LongAfter + 60, "OAK"));
        Assert.Null(HeldSince("H"));
        Assert.Empty(Evaluate(LongAfter + 500, "OAK"));
        Assert.True(Stands("C2", approved: false));
    }

    [Fact]
    public void DepartureUnsafeForAnotherReason_HoldsNobody_AndItsTimeRunsOnUnlessANewerRequestIsLetPast()
    {
        CrossingCheck claimed = Departing(Claiming("C1"), NotYetClaiming("C2"), NotYetClaiming("C3"));
        AskCrossing("OAK", "H", 10, "28L", claimed);
        Ask("C2", 20, Safe("C2"));

        Assert.Empty(Evaluate(LongAfter, "OAK"));

        _checks.ByAircraft["H"] = claimed with { CrosserHeld = true };
        _checks.ByAircraft["C2"] = Unsafe("C2");

        Assert.Empty(Evaluate(LongAfter + 50, "OAK"));
        Assert.Equal(LongAfter, HeldSince("H"));

        _checks.ByAircraft["C2"] = Safe("C2");

        Assert.Equal([Said(CoordinationStep.Approved, "C2")], Evaluate(LongAfter + 60, "OAK"));
        Assert.Null(HeldSince("H"));

        _checks.ByAircraft["H"] = claimed;
        Ask("C3", 30, Safe("C3"));

        Assert.Empty(Evaluate(LongAfter + 90, "OAK"));
        Assert.Empty(Evaluate(LongAfter + 209.9, "OAK"));
        Assert.Equal([Said(CoordinationStep.Approved, "C3")], Evaluate(LongAfter + 210, "OAK"));
    }

    [Theory]
    [InlineData(120, 60, 1, new[] { 120, 240, 360, 480, 600, 720, 840, 960, 1080, 1200, 1320, 1440, 1560, 1680, 1800 })]
    [InlineData(120, 0, 1, new[] { 121, 241, 361, 481, 601, 721, 841, 961, 1081, 1201, 1321, 1441, 1561, 1681 })]
    [InlineData(180, 0, 100, new[] { 120, 280, 460, 640, 820, 1000, 1180, 1360, 1540, 1720 })]
    [InlineData(260, 0, 140, new[] { 140, 400, 660, 920, 1180, 1440, 1700 })]
    public void NewerGateThatOpensAndShuts_LetsOnePastAtTheFirstSafePassAfterEachBound(int every, int shutFrom, int shutFor, int[] expected)
    {
        AskCrossing("OAK", "H", 10, "28L", DepartingAgainstAClaimThatNeverEnds("H"));
        AskQueue();

        List<(int Second, string AircraftId)> approved = Drive(second => SetQueueGate(IsShut(second, every, shutFrom, shutFor)));

        Assert.Equal(expected.Zip(Queue), approved);
    }

    [Theory]
    [InlineData(45, 30, 40, 40)]
    [InlineData(60, 1, 60, 1)]
    public void DepartureShutWhileTheNewerIsShutToo_CountsOn(int departureFrom, int departureFor, int newerFrom, int newerFor)
    {
        CrossingCheck claimed = DepartingAgainstAClaimThatNeverEnds("H");
        AskCrossing("OAK", "H", 10, "28L", claimed);
        AskQueue();

        List<(int Second, string AircraftId)> approved = Drive(second =>
        {
            _checks.ByAircraft["H"] = claimed with { CrosserHeld = IsShut(second, 120, departureFrom, departureFor) };
            SetQueueGate(IsShut(second, 120, newerFrom, newerFor));
        });

        int[] expected = [120, 240, 360, 480, 600, 720, 840, 960, 1080, 1200, 1320, 1440, 1560, 1680, 1800];
        Assert.Equal(expected.Zip(Queue), approved);
    }

    [Fact]
    public void DepartureShutInTheMiddleOfItsHold_LetsTheNewerPast_AndCountsAfreshForTheNextOnes()
    {
        CrossingCheck claimed = DepartingAgainstAClaimThatNeverEnds("H");
        AskCrossing("OAK", "H", 10, "28L", claimed);
        Ask("C02", 20, Safe("C02"));

        List<(int Second, string AircraftId)> approved = Drive(second =>
        {
            _checks.ByAircraft["H"] = claimed with { CrosserHeld = second is >= 45 and < 75 };
            AskAtSecond(second, 80, "C03");
            AskAtSecond(second, 100, "C04");
        });

        int started = FirstPassThoughtOver("C03", 80);
        Assert.Equal([(45, "C02"), (started + 120, "C03"), (started + 240, "C04")], approved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HeldRequestDropped_WithAnotherNewerOneThere_TheTimeRunsOn(bool otherStillInItsThinkTime)
    {
        AskCrossing("OAK", "H", 10, "28L", DepartingAgainstAClaimThatNeverEnds("H"));
        Ask("C02", 20, Safe("C02"));
        if (!otherStillInItsThinkTime)
        {
            Ask("C03", 30, Unsafe("C03"));
        }

        List<(int Second, string AircraftId)> approved = Drive(second =>
        {
            if (otherStillInItsThinkTime)
            {
                AskAtSecond(second, 59, "C03");
            }
            else
            {
                _checks.ByAircraft["C03"] = second < 80 ? Unsafe("C03") : Safe("C03");
            }

            DropAtSecond(second, 60, "C02");
        });

        Assert.True(FirstPassThoughtOver("C03", 59) > 60);
        Assert.Equal([(120, "C03")], approved);
    }

    [Fact]
    public void HeldRequestDropped_WithNoOtherThere_ALaterOneStartsTheTimeAfresh()
    {
        AskCrossing("OAK", "H", 10, "28L", DepartingAgainstAClaimThatNeverEnds("H"));
        Ask("C02", 20, Safe("C02"));

        List<(int Second, string AircraftId)> approved = Drive(second =>
        {
            DropAtSecond(second, 60, "C02");
            AskAtSecond(second, 100, "C03");
        });

        Assert.Equal([(FirstPassThoughtOver("C03", 100) + 120, "C03")], approved);
    }

    [Theory]
    [InlineData(false, null, 181)]
    [InlineData(true, LongAfter, 120)]
    public void HeldRequestThatHasToGoFirstForOnePass_EndsTheTimeOnlyIfNoOtherIsLeft(bool otherIsThere, double? heldSinceAfterIt, int approvedAt)
    {
        CrossingCheck goesFirst = Unsafe("C02") with { Holders = [Cleared("H") with { HeldForRelease = true }] };
        AskCrossing("OAK", "H", 10, "28L", DepartingAgainstAClaimThatNeverEnds("H"));
        Ask("C02", 20, Safe("C02"));
        if (otherIsThere)
        {
            Ask("C03", 30, Unsafe("C03"));
        }

        double? heldSince = double.NaN;
        List<(int Second, string AircraftId)> approved = Drive(second =>
        {
            _checks.ByAircraft["C02"] = second == 60 ? goesFirst : Safe("C02");
            heldSince = second == 61 ? HeldSince("H") : heldSince;
        });

        Assert.Equal(heldSinceAfterIt, heldSince);
        Assert.Equal([(approvedAt, "C02")], approved);
    }

    [Fact]
    public void OverlappingClaimsThatOutlastTheBound_LetOneNewerRequestPast_ThenTheDepartureGoes()
    {
        List<(int Second, string AircraftId)> approved = DriveAgainstTwoClaims(firstEnds: 110, secondStarts: 60, secondEnds: 170);

        Assert.Equal([(120, "C02"), (170, "H"), (171, "C03"), (171, "C04")], approved);
    }

    [Fact]
    public void OverlappingClaimsThatEndWithinTheBound_LetTheDepartureGoFirst()
    {
        List<(int Second, string AircraftId)> approved = DriveAgainstTwoClaims(firstEnds: 60, secondStarts: 50, secondEnds: 119);

        Assert.Equal([(119, "H"), (120, "C02"), (120, "C03"), (120, "C04")], approved);
    }

    [Fact]
    public void NewerRequestStillInItsThinkTime_DoesNotStartTheTime()
    {
        AskCrossing("OAK", "H", 10, "28L", DepartingAgainstAClaimThatNeverEnds("H"));

        List<(int Second, string AircraftId)> approved = Drive(second => AskAtSecond(second, 0, "C02"));

        int started = FirstPassThoughtOver("C02", 0);
        Assert.True(started > 0);
        Assert.Equal([(started + 120, "C02")], approved);
    }

    [Fact]
    public void TwoOlderDepartures_OneUnsafeNowAndThen_LetANewerRequestPastOnceBothHaveRunOut()
    {
        CrossingCheck second = DepartingAgainstAClaimThatNeverEnds("H2");
        AskCrossing("OAK", "H1", 10, "28L", DepartingAgainstAClaimThatNeverEnds("H1"));
        AskCrossing("OAK", "H2", 15, "28L", second);
        AskQueue();

        List<(int Second, string AircraftId)> approved = Drive(now =>
            _checks.ByAircraft["H2"] = second with { CrosserHeld = (now < 10) || IsShut(now, 100, 40, 1) }
        );

        int[] expected = [130, 250, 370, 490, 610, 730, 850, 970, 1090, 1210, 1330, 1450, 1570, 1690];
        Assert.Equal(expected.Zip(Queue), approved);
    }

    [Fact]
    public void TwoOlderDepartures_MustBothHaveHeldForTheBound()
    {
        CrossingCheck second = Departing("H2", "28R", "10L", NotYetClaiming("C2"), Claiming("X"));
        AskCrossing("OAK", "H1", 10, "28L", Departing("H1", "28R", "10L", NotYetClaiming("C2"), Claiming("X")));
        AskCrossing("OAK", "H2", 15, "28L", second with { CrosserHeld = true });
        Ask("C2", 20, Safe("C2"));

        Assert.Empty(Evaluate(LongAfter, "OAK"));

        _checks.ByAircraft["H2"] = second;

        Assert.Empty(Evaluate(LongAfter + 10, "OAK"));
        Assert.Empty(Evaluate(LongAfter + 120, "OAK"));
        Assert.Empty(Evaluate(LongAfter + 129.9, "OAK"));
        Assert.Equal([Said(CoordinationStep.Approved, "C2")], Evaluate(LongAfter + 130, "OAK"));
    }

    [Fact]
    public void RequestAtAnotherAirport_HasNoPartInTheHold()
    {
        AskCrossing("OAK", "H", 10, "28L", Departing(Claiming("C1"), NotYetClaiming("C2")));
        AskAt("SFO", "C2", 20, Safe("C2"));

        Assert.Equal([Said(CoordinationStep.Approved, "C2")], Evaluate(LongAfter, "OAK", "SFO"));
        Assert.Null(HeldSince("H"));
    }

    private static CrossingCheck? CheckOfTheDeparture(Older older) =>
        older switch
        {
            Older.SafeButForAnothersClaim => Departing(Claiming("C1"), NotYetClaiming("C2")),
            Older.Held => Departing(NotYetClaiming("C2")) with { CrosserHeld = true },
            Older.AnotherMayTakeOffFromItsCrossedRunway => Departing(NotYetClaiming("C2")) with { Holders = [Cleared("C1")] },
            Older.HasNoUnclearedBarAhead => null,
            Older.HasAThirdRunwayToCrossFirst => WithAThirdRunwayFirst(Departing(NotYetClaiming("C2"))),
            Older.HasNoTakeoffClearance => Safe("H"),
            Older.AClaimantAgainstItWaitsOnTheNewer => Departing(Claiming("C1"), NotYetClaiming("C2")),
            Older.OneThatDoesNotClaimWaitsOnTheNewer => Departing(NotYetClaiming("C1"), NotYetClaiming("C2")),
            Older.TheNewerWaitsOnIt => Departing(NotYetClaiming("C2") with { WaitsOnCrosser = true }),
            Older.TheNewerIsQueuedBehindIt => Departing(
                NotYetClaiming("C2") with
                {
                    ToCrossersBarFt = 900,
                    Claim = NotYetClaiming("C2").Claim with { NextBarFt = 1000 },
                }
            ),
            Older.TheNewerIsStuckBehindAnother => Departing(NotYetClaiming("C2") with { OwnBar = new OwnBar(200, true, ["X"]) }),
            Older.SafeNow
            or Older.ApprovedAndNotUsed
            or Older.UsedAndStillToTakeOff
            or Older.UsedAndGonePast
            or Older.ItWaitsOnTheNewer
            or Older.ItIsBehindTheNewerToItsBar
            or Older.ItIsHeldForRelease
            or Older.AskedAfterTheNewer
            or Older.AtAnotherField => Departing(NotYetClaiming("C2")),
            _ => throw new ArgumentOutOfRangeException(nameof(older), older, "Not a case of this test"),
        };

    private static CrossingCheck CheckOfTheNewer(Older older) =>
        older switch
        {
            Older.UsedAndStillToTakeOff => Safe("C2") with { Holders = [Cleared("H")] },
            Older.ItWaitsOnTheNewer => Safe("C2") with { Holders = [Cleared("H") with { WaitsOnCrosser = true }] },
            Older.ItIsBehindTheNewerToItsBar => Safe("C2") with { Holders = [Behind("H") with { ToCrossersBarFt = 900 }] },
            Older.ItIsHeldForRelease => Safe("C2") with { Holders = [Behind("H") with { HeldForRelease = true }] },
            Older.AClaimantAgainstItWaitsOnTheNewer or Older.OneThatDoesNotClaimWaitsOnTheNewer => Safe("C2") with { WaitingOnCrosser = ["C1"] },
            _ => Safe("C2"),
        };

    private static CrossingCheck WithAThirdRunwayFirst(CrossingCheck check) =>
        check with
        {
            OtherRunways = [check.OtherRunways[0] with { CrosserHasAnotherCrossingFirst = true }],
        };

    /// <summary>"H", across one runway and cleared for takeoff from 28R.</summary>
    private static CrossingCheck Departing(params Claimant[] others) => Departing("H", "28R", "10L", others);

    private static CrossingCheck Departing(string aircraftId, string end1, string end2, params Claimant[] others) =>
        Safe(aircraftId) with
        {
            OtherRunways = [new OtherTakeoffRunway(new ClaimRunway("OAK", end1, end2), CrosserHasAnotherCrossingFirst: false, others)],
        };

    private static TakeoffHolder Cleared(string aircraftId) =>
        new(aircraftId, HeldForRelease: false, WaitsOnCrosser: false, GoesStraightOnto: true, CrossingLeft: false, ToCrossersBarFt: null);

    /// <summary>A departure with a crossing of its own still ahead, as it stands to the runway it takes off from.</summary>
    private static TakeoffHolder Behind(string aircraftId) => Cleared(aircraftId) with { GoesStraightOnto = false, CrossingLeft = true };

    /// <summary>An aircraft that claims the runway only once its crossing of it is approved.</summary>
    private static Claimant NotYetClaiming(string aircraftId) =>
        new(
            new ClaimRow(aircraftId, OnGroundAtField: false, AcrossBy.None, null, CrossBeingIssued: false, HeldAtCrossingBar: false, null),
            WaitsOnCrosser: false,
            ToCrossersBarFt: null,
            OwnBar: null
        );

    /// <summary>An aircraft crossing the runway now, though nobody asked for it.</summary>
    private static Claimant Claiming(string aircraftId)
    {
        Claimant idle = NotYetClaiming(aircraftId);
        return idle with { Claim = idle.Claim with { OnGroundAtField = true, AcrossBy = AcrossBy.Crossing } };
    }

    /// <summary>A departure from 28R that the whole queue would hold up, with a claim against it for ever.</summary>
    private static CrossingCheck DepartingAgainstAClaimThatNeverEnds(string aircraftId) =>
        Departing(aircraftId, "28R", "10L", [Claiming("C01"), .. Queue.Select(NotYetClaiming)]);

    /// <summary>"H" and three newer requests, with one claim against it from the start and another from later on.</summary>
    private List<(int Second, string AircraftId)> DriveAgainstTwoClaims(int firstEnds, int secondStarts, int secondEnds)
    {
        AskCrossing("OAK", "H", 10, "28L", null);
        foreach (string aircraftId in Queue.Take(3))
        {
            Ask(aircraftId, 20, Safe(aircraftId));
        }

        return Drive(second =>
        {
            Claimant first = second < firstEnds ? Claiming("C00") : NotYetClaiming("C00");
            Claimant other = (second >= secondStarts) && (second < secondEnds) ? Claiming("C01") : NotYetClaiming("C01");
            _checks.ByAircraft["H"] = Departing([first, other, .. Queue.Select(NotYetClaiming)]);
        });
    }

    /// <summary>
    /// Passes once a second for half an hour, second 0 and the last included. An approved aircraft is told to cross at once, and is
    /// across by the next pass.
    /// </summary>
    /// <param name="traffic">Sets the traffic and the requests of a second, before its pass.</param>
    /// <returns>Who was approved at which second.</returns>
    private List<(int Second, string AircraftId)> Drive(Action<int> traffic)
    {
        var active = new HashSet<string>([Ground, Tower], StringComparer.Ordinal);
        List<(int Second, string AircraftId)> approved = [];
        for (int second = 0; second <= HalfAnHour; second++)
        {
            _ledger.Prune(request => request.IsUsed, active);
            traffic(second);
            foreach (CoordinationSaid said in Evaluate(LongAfter + second, "OAK"))
            {
                Assert.Equal(CoordinationStep.Approved, said.Step);
                _ledger.Use(said.AircraftId, Bar);
                approved.Add((second, said.AircraftId));
            }
        }

        return approved;
    }

    private void AskQueue()
    {
        foreach (string aircraftId in Queue)
        {
            Ask(aircraftId, 20, Safe(aircraftId));
        }
    }

    private void SetQueueGate(bool isShut)
    {
        foreach (string aircraftId in Queue)
        {
            _checks.ByAircraft[aircraftId] = isShut ? Unsafe(aircraftId) : Safe(aircraftId);
        }
    }

    private void AskAtSecond(int second, int asked, string aircraftId)
    {
        if (second == asked)
        {
            Ask(aircraftId, LongAfter + asked, Safe(aircraftId));
        }
    }

    private void DropAtSecond(int second, int dropped, string aircraftId)
    {
        if (second == dropped)
        {
            IEnumerable<string> others = _ledger.UnusedRequests("OAK").Select(request => request.AircraftId).Where(id => id != aircraftId);
            _ledger.KeepRequests(Ground, others.ToHashSet(StringComparer.Ordinal));
        }
    }

    private static bool IsShut(int second, int every, int shutFrom, int shutFor) =>
        (second % every >= shutFrom) && (second % every < shutFrom + shutFor);

    private static int FirstPassThoughtOver(string aircraftId, int asked) =>
        (int)Math.Ceiling(asked + Pacing.ThinkSeconds(aircraftId, ApproveCrossing.RuleName));

    private IReadOnlyList<CoordinationSaid> Evaluate(double nowSeconds, params string[] fieldIds) =>
        ApproveCrossing.Evaluate(Tower, fieldIds, nowSeconds, _ledger, _checks);

    private double? HeldSince(string aircraftId) =>
        _ledger.UnusedRequests("OAK").Single(request => request.AircraftId == aircraftId).HoldingBackSinceSeconds;

    private bool Stands(string aircraftId, bool approved) =>
        _ledger.IsRequested(aircraftId, Bar) && ((_ledger.ApprovalFor(aircraftId, Bar) is not null) == approved);

    private void AskApproved(string aircraftId, double atSeconds, CrossingCheck? check)
    {
        Ask(aircraftId, atSeconds, check);
        _ledger.Approve(aircraftId, Bar, Tower, atSeconds);
    }

    private void Ask(string aircraftId, double atSeconds, CrossingCheck? check) => AskAt("OAK", aircraftId, atSeconds, check);

    private void AskAt(string fieldId, string aircraftId, double atSeconds, CrossingCheck? check) =>
        AskCrossing(fieldId, aircraftId, atSeconds, "28R", check);

    private void AskCrossing(string fieldId, string aircraftId, double atSeconds, string runwayEnd, CrossingCheck? check)
    {
        _checks.ByAircraft[aircraftId] = check;
        _ledger.Request(
            new CrossingRequest
            {
                AircraftId = aircraftId,
                BarNode = Bar,
                FieldId = fieldId,
                RunwayEndId = runwayEnd,
                RunwayEnd = runwayEnd,
                At = "B",
                RequestedBy = Ground,
                RequestedAtSeconds = atSeconds,
            }
        );
    }

    private static CoordinationSaid Said(CoordinationStep step, string aircraftId) => Said(step, aircraftId, "28R");

    private static CoordinationSaid Said(CoordinationStep step, string aircraftId, string runwayEnd) => new(step, Tower, aircraftId, runwayEnd, "B");

    private static CrossingCheck Safe(string aircraftId) =>
        new()
        {
            Question = new CrossingQuestion(aircraftId, 60, []),
            Runway = new RunwayPicture { Id = "28R/10L", Users = [] },
            CrosserHeld = false,
            CrosserToBarFt = 0,
            Holders = [],
            OtherRunways = [],
            WaitingOnCrosser = [],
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
