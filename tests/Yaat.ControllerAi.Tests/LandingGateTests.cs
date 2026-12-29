using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>When an arrival may be cleared to land to a full stop, by hand-written rows.</summary>
public class LandingGateTests
{
    private const double Now = 1000;
    private const string Other = "OTHER";
    private const string DepartureRule = "3-10-3.a.2";
    private const string LandingRule = "3-10-3.a.1";

    /// <summary>Lag 5 s, line-up 26 s, 41.5 s of roll to the separation and 10 s to spare: SFO 28R, from the hold short.</summary>
    private const double NeedsBehindTheB738 = 82.5;

    private static readonly DepartureRow B738AtHoldShort = new()
    {
        AircraftId = Other,
        HeldForRelease = false,
        SuperOrHeavyInMotion = false,
        CrossingLeft = false,
        InPosition = false,
        LiningUp = false,
        SecondsToBar = 0,
        SeparationAfterRoll = new SeparationAfterRoll(21.5, 31.5, 41.5),
    };

    private static readonly LandingLeader.ArrivalAhead Leader = ArrivalNamed(Other);

    [Fact]
    public void EmptyRunway_IsOpenWithNoClosingTimeAndNobodyToTell()
    {
        GateResult result = LandingGate.Judge(Question(100));

        Assert.True(result.IsOpen);
        Assert.Null(result.OpensAtSeconds);
        Assert.Null(result.ClosesAtSeconds);
        Assert.Empty(result.TrafficToTell);
    }

    [Fact]
    public void FollowerWhoseTimeOrDistanceIsNotKnown_Closes()
    {
        LandingQuestion question = Question(100);
        var block = new GateBlock(GateBlockKind.Arrival, null, LandingRule, null);

        AssertOnly(block, question with { Follower = question.Follower with { SecondsToThreshold = null } });
        AssertOnly(block, question with { Follower = question.Follower with { DistanceNm = null } });
    }

    [Fact]
    public void B738ClearedFromTheHoldShortAtSfo_NeedsItsLineUpItsRollAndTenSeconds()
    {
        AssertOpenOn([Other], Question(NeedsBehindTheB738, Cleared(B738AtHoldShort)));
        AssertOnly(DepartureBlock(null), Question(NeedsBehindTheB738 - 0.1, Cleared(B738AtHoldShort)));
    }

    [Theory]
    [InlineData(RunwayCategory.I, 62.5)]
    [InlineData(RunwayCategory.II, 72.5)]
    [InlineData(RunwayCategory.III, 82.5)]
    public void ClearedDeparture_IsJudgedByTheFollowersCategory(RunwayCategory category, double needsSeconds)
    {
        LandingQuestion question = Question(needsSeconds, Cleared(B738AtHoldShort));
        LandingRow follower = question.Follower with { Category = category };

        AssertOpenOn([Other], question with { Follower = follower });
        AssertOnly(DepartureBlock(null), question with { Follower = follower with { SecondsToThreshold = needsSeconds - 0.5 } });
    }

    [Theory]
    [InlineData(true, true, 0, 82.5)]
    [InlineData(false, false, 20, 102.5)]
    public void ClearedDeparture_CountsWhatIsLeftOfItsLineUpAndTaxi(bool inPosition, bool liningUp, double secondsToBar, double needsSeconds)
    {
        DepartureRow departure = B738AtHoldShort with { InPosition = inPosition, LiningUp = liningUp, SecondsToBar = secondsToBar };

        AssertOpenOn([Other], Question(needsSeconds, Cleared(departure)));
        AssertOnly(DepartureBlock(null), Question(needsSeconds - 0.5, Cleared(departure)));
    }

    [Fact]
    public void ClearedDepartureWhoseWayOrSeparationIsNotKnown_Closes()
    {
        AssertOnly(DepartureBlock(null), Question(100_000, Cleared(B738AtHoldShort with { SecondsToBar = null })));
        AssertOnly(
            DepartureBlock(null),
            Question(100_000, Cleared(B738AtHoldShort with { SeparationAfterRoll = new SeparationAfterRoll(21.5, 31.5, null) }))
        );
    }

    [Fact]
    public void ClearedDepartureThatCannotRollYet_Closes()
    {
        AssertOnly(DepartureBlock(null), Question(100_000, Cleared(B738AtHoldShort with { HeldForRelease = true })));
        AssertOnly(DepartureBlock(null), Question(100_000, Cleared(B738AtHoldShort with { CrossingLeft = true })));
    }

    /// <summary>The wait for a super or heavy to stop binds its takeoff clearance, which it has (7110.65 3-9-6.c).</summary>
    [Fact]
    public void ClearedSuperOrHeavyStillMoving_IsOpen() =>
        AssertOpenOn([Other], Question(100_000, Cleared(B738AtHoldShort with { SuperOrHeavyInMotion = true })));

    /// <summary>What has run since the clearance is off the latest start of the roll.</summary>
    [Fact]
    public void ClearedDeparture_CountsWhatHasRunSinceItsClearance()
    {
        AssertOpenOn([Other], Question(85, Cleared(B738AtHoldShort)));
        AssertOpenOn([Other], Question(82, Cleared(B738AtHoldShort, secondsSinceCleared: 3)));
    }

    [Fact]
    public void ClearedDepartureNotRollingAtItsLatestStart_ClosesWithNoOpeningTime() =>
        AssertOnly(DepartureBlock(null), Question(100_000, Cleared(B738AtHoldShort, secondsSinceCleared: 31)));

    [Fact]
    public void RollingDeparture_ClosesUntilItsSeparationUnlessItHasItTenSecondsAhead()
    {
        AssertOpenOn([Other], Question(40, Rolling(30)));
        AssertOnly(DepartureBlock(Now + 30), Question(39.9, Rolling(30)));
    }

    [Fact]
    public void RollingDepartureThatHasItsSeparation_IsNoTraffic() => AssertOpenOn([], Question(1, Rolling(0)));

    [Fact]
    public void RollingDepartureWhoseSeparationIsNotKnown_ClosesWithNoOpeningTime() =>
        AssertOnly(DepartureBlock(null), Question(100_000, Rolling(null)));

    /// <summary>One still on the centreline counts as one turning off.</summary>
    [Theory]
    [InlineData(SurfaceUseKind.LanderOnPavement, GateBlockKind.RunwayOccupied, false)]
    [InlineData(SurfaceUseKind.LanderOnPavement, GateBlockKind.RunwayOccupied, true)]
    [InlineData(SurfaceUseKind.LanderOffPavement, GateBlockKind.RunwayFouled, true)]
    public void LanderClearInTwentySeconds_ClosesUntilThenUnlessThatIsFiveSecondsAhead(SurfaceUseKind kind, GateBlockKind blocks, bool turningOff)
    {
        var lander = new SurfaceUse(Other, kind, turningOff, ClearSeconds: 20);

        AssertOpenOn([Other], Question(25) with { Surface = [lander] });
        AssertOnly(new GateBlock(blocks, Other, LandingRule, Now + 20), Question(24.9) with { Surface = [lander] });
        AssertOnly(new GateBlock(blocks, Other, LandingRule, null), Question(100_000) with { Surface = [lander with { ClearSeconds = null }] });
    }

    /// <summary>A clear time says nothing for an aircraft that has not landed.</summary>
    [Theory]
    [InlineData(SurfaceUseKind.OnSurface, GateBlockKind.RunwayOccupied, LandingRule)]
    [InlineData(SurfaceUseKind.Fouling, GateBlockKind.RunwayFouled, LandingRule)]
    [InlineData(SurfaceUseKind.Crossing, GateBlockKind.CrossingInProgress, "3-1-3")]
    [InlineData(SurfaceUseKind.LiningUp, GateBlockKind.LineUpOperation, "3-10-5.e.1")]
    public void OtherUseOfTheSurface_ClosesWithNoOpeningTime(SurfaceUseKind kind, GateBlockKind blocks, string rule) =>
        AssertOnly(new GateBlock(blocks, Other, rule, null), Question(100_000) with { Surface = [new SurfaceUse(Other, kind, true, 1)] });

    [Fact]
    public void UndefinedUseOfTheSurface_Throws() =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            LandingGate.Judge(Question(100) with { Surface = [new SurfaceUse(Other, (SurfaceUseKind)99, false, null)] })
        );

    [Fact]
    public void CrossingClaimant_ClosesWithNoOpeningTime() =>
        AssertOnly(new GateBlock(GateBlockKind.CrossingInProgress, Other, "3-1-3", null), Question(100_000) with { CrossingClaimants = [Other] });

    [Fact]
    public void AircraftInPosition_ClosesWithNoOpeningTime() =>
        AssertOnly(new GateBlock(GateBlockKind.LineUpOperation, Other, "3-10-5.e.1", null), Question(100_000, new LandingLeader.InPosition(Other)));

    [Fact]
    public void AircraftClearedForTakeoffInPosition_ClosesWithNoOpeningTime() =>
        AssertOnly(new GateBlock(GateBlockKind.LineUpOperation, Other, "3-10-5.e.1", null), Question(77, new LandingLeader.InPosition(Other)));

    [Fact]
    public void ArrivalAhead_ClosesUnlessItsLandingIsOverInTime()
    {
        AssertOpenOn([Other], Question(135, Leader));
        AssertOnly(ArrivalBlock(Other), Question(134.9, Leader));
        AssertOpenOn([Other], Question(130, Leader with { LandingIntervalSeconds = 70 }));
        AssertOnly(ArrivalBlock(Other), Question(100_000, Leader with { LatestSeconds = null }));
    }

    [Fact]
    public void ArrivalAheadNotClearedToLandOrNotLandingFullStop_Closes()
    {
        AssertOnly(ArrivalBlock(Other), Question(100_000, Leader with { ClearedToLand = false }));
        AssertOnly(ArrivalBlock(Other), Question(100_000, Leader with { WillNotLandFullStop = true }));
    }

    /// <summary>The follower is 100 s and 5 NM out; the other arrival would close the gate if it were ahead.</summary>
    [Theory]
    [InlineData(4.9, 150.0, Other, true)]
    [InlineData(6.0, 99.9, Other, true)]
    [InlineData(6.0, 150.0, Other, false)]
    [InlineData(5.0, 150.0, "A", false)]
    [InlineData(6.0, 100.0, "A", false)]
    [InlineData(5.0, 100.0, "A", true)]
    [InlineData(5.0, 100.0, Other, false)]
    [InlineData(null, 150.0, Other, true)]
    [InlineData(6.0, null, Other, true)]
    public void Arrival_IsAheadByAShorterPathOrLessTime_AndByItsIdWhenLevel(double? distanceNm, double? seconds, string id, bool ahead)
    {
        LandingQuestion question = Question(
            100,
            ArrivalNamed(id) with
            {
                DistanceNm = distanceNm,
                SecondsToThreshold = seconds,
                ClearedToLand = false,
            }
        );

        if (ahead)
        {
            AssertOnly(ArrivalBlock(id), question);
        }
        else
        {
            AssertOpenOn([], question);
        }
    }

    /// <summary>OAK 28R: the C172 has the shorter path and the jet the shorter time, so each is ahead of the other.</summary>
    [Fact]
    public void SlowArrivalOnAShorterPathAndAFastOneOnALonger_CloseForEachOther()
    {
        LandingQuestion c172 = Question(166, ArrivalNamed("JET") with { DistanceNm = 5, SecondsToThreshold = 106, LatestSeconds = 129 });
        LandingQuestion jet = Question(
            106,
            ArrivalNamed("C172") with
            {
                DistanceNm = 3,
                SecondsToThreshold = 166,
                LatestSeconds = 166,
                LandingIntervalSeconds = 70,
            }
        );

        AssertOnly(ArrivalBlock("JET"), c172 with { Follower = new LandingRow("C172", RunwayCategory.I, 166, 3) });
        AssertOnly(ArrivalBlock("C172"), jet with { Follower = new LandingRow("JET", RunwayCategory.III, 106, 5) });
    }

    [Theory]
    [InlineData(OtherEndUse.SameRunway)]
    [InlineData(OtherEndUse.CloseParallel)]
    public void UseFromTheOtherEnd_ClosesWithNoOpeningTime(OtherEndUse use)
    {
        LeaderRow row = Leaders.Row(Leaders.Wake(Other, WakeCategory.F)) with { UsesFromOtherEnd = use };

        AssertOnly(OppositeBlock("3-9-6.j", null), Question(100_000) with { Opposite = [row] });
    }

    [Theory]
    [InlineData(-100, 80.0)]
    [InlineData(-179.5, 0.5)]
    [InlineData(-180, null)]
    public void B763GoneFromTheOtherEnd_ClosesForAB738ForThreeMinutes(double airborne, double? waitSeconds)
    {
        LandingQuestion question = Question(100_000) with { Opposite = [Gone(WakeCategory.C, WakeCategory.F, Now + airborne)] };

        if (waitSeconds is { } wait)
        {
            AssertOnly(OppositeBlock("3-9-6.j", Now + wait), question);
        }
        else
        {
            AssertOpenOn([], question);
        }
    }

    [Fact]
    public void DepartureFromTheOtherEndWithNoLiftoffTime_ClosesWithNoOpeningTime() =>
        AssertOnly(OppositeBlock("3-9-6.j", null), Question(100_000) with { Opposite = [Gone(WakeCategory.C, WakeCategory.F, null)] });

    /// <summary>What a category I owes behind a category F, G or H there is for takeoffs alone; behind a category E it is not.</summary>
    [Theory]
    [InlineData(WakeCategory.E, "3-9-6.k")]
    [InlineData(WakeCategory.F, null)]
    [InlineData(WakeCategory.G, null)]
    [InlineData(WakeCategory.H, null)]
    public void CategoryIBehindADepartureFromTheOtherEnd_OwesNoTakeoffInterval(WakeCategory lead, string? rule)
    {
        LeaderRow gone = Gone(lead, WakeCategory.I, Now);
        LandingQuestion question = Question(100_000) with { Opposite = [gone with { Wake = gone.Wake with { FromIntersection = true } }] };

        if (rule is not null)
        {
            AssertOnly(OppositeBlock(rule, Now + 180), question);
        }
        else
        {
            AssertOpenOn([], question);
        }
    }

    [Fact]
    public void LanderAheadThatIsClearInTime_DoesNotHideOneStopped()
    {
        SurfaceUse clear = new("CLEAR", SurfaceUseKind.LanderOnPavement, TurningOff: true, ClearSeconds: 5);
        SurfaceUse stopped = new("STOPPED", SurfaceUseKind.LanderOnPavement, TurningOff: false, ClearSeconds: null);

        AssertOnly(new GateBlock(GateBlockKind.RunwayOccupied, "STOPPED", LandingRule, null), Question(100) with { Surface = [clear, stopped] });
    }

    [Fact]
    public void AircraftThatClosesTwice_IsListedForTheBlockThatEndsLast()
    {
        SurfaceUse lander = new(Other, SurfaceUseKind.LanderOnPavement, TurningOff: false, ClearSeconds: 60);
        LandingQuestion question = Question(30) with { Surface = [lander], Opposite = [Gone(WakeCategory.C, WakeCategory.F, Now - 100)] };

        AssertOnly(OppositeBlock("3-9-6.j", Now + 80), question);
        AssertOnly(new GateBlock(GateBlockKind.CrossingInProgress, Other, "3-1-3", null), question with { CrossingClaimants = [Other] });
    }

    [Fact]
    public void Blocks_AreListedByKindThenAircraft_AndOpenWithTheLast()
    {
        SurfaceUse[] landers = [new("B", SurfaceUseKind.LanderOnPavement, false, 60), new("C", SurfaceUseKind.LanderOnPavement, false, 40)];
        LandingQuestion question = Question(30, new LandingLeader.RollingDeparture("A", 50)) with { Surface = landers };
        GateBlock[] expected =
        [
            new(GateBlockKind.RunwayOccupied, "B", LandingRule, Now + 60),
            new(GateBlockKind.RunwayOccupied, "C", LandingRule, Now + 40),
            new(GateBlockKind.PrecedingDeparture, "A", DepartureRule, Now + 50),
        ];
        GateResult result = LandingGate.Judge(question);

        Assert.Equal(expected, result.Blocks);
        Assert.Equal(Now + 60, result.OpensAtSeconds);
        Assert.Empty(result.TrafficToTell);
    }

    [Fact]
    public void TrafficToTell_IsInTheOrderItIsAhead_ThenById()
    {
        LandingLeader[] ahead = [ArrivalNamed("A"), Cleared(B738AtHoldShort with { AircraftId = "B" }), new LandingLeader.RollingDeparture("C", 20)];
        SurfaceUse[] surface = [new("D", SurfaceUseKind.LanderOnPavement, false, 10), new("E", SurfaceUseKind.LanderOffPavement, true, 10)];

        AssertOpenOn(["D", "E", "C", "B", "A"], Question(200, ahead) with { Surface = surface });
    }

    /// <summary>An arrival is out of the way once it has landed and left the runway, not when it reaches the threshold.</summary>
    [Fact]
    public void TrafficToTell_PutsAnArrivalAfterItsLandingInterval()
    {
        LandingLeader.ArrivalAhead arrival = ArrivalNamed("A") with { SecondsToThreshold = 35, LatestSeconds = 35 };

        AssertOpenOn(["B", "A"], Question(200, arrival, new LandingLeader.RollingDeparture("B", 40)));
        AssertOpenOn(["B", "A"], Question(200, arrival, Cleared(B738AtHoldShort with { AircraftId = "B" })));
    }

    private static LandingLeader.ArrivalAhead ArrivalNamed(string id) =>
        new(
            id,
            DistanceNm: 2,
            SecondsToThreshold: 50,
            LatestSeconds: 60,
            LandingIntervalSeconds: 75,
            ClearedToLand: true,
            WillNotLandFullStop: false
        );

    private static LandingLeader.ClearedDeparture Cleared(DepartureRow departure, double secondsSinceCleared = 0) =>
        new(departure, secondsSinceCleared);

    private static LandingLeader.RollingDeparture Rolling(double? seconds) => new(Other, seconds);

    private static LeaderRow Gone(WakeCategory lead, WakeCategory follower, double? airborne) =>
        Leaders.Row(Leaders.Wake(Other, lead) with { DepartureCategory = follower, Departed = Leaders.FromOtherEnd(Leaders.Same, airborne) });

    private static GateBlock DepartureBlock(double? opensAt) => new(GateBlockKind.PrecedingDeparture, Other, DepartureRule, opensAt);

    private static GateBlock ArrivalBlock(string id) => new(GateBlockKind.Arrival, id, LandingRule, null);

    private static GateBlock OppositeBlock(string rule, double? opensAt) => new(GateBlockKind.OppositeDirection, Other, rule, opensAt);

    private static LandingQuestion Question(double secondsToThreshold, params LandingLeader[] ahead) =>
        new()
        {
            NowSeconds = Now,
            LagSeconds = 5,
            Follower = new LandingRow("FOLLOWER", RunwayCategory.III, secondsToThreshold, DistanceNm: 5),
            RunwayEnd = "28R",
            Ahead = ahead,
            Surface = [],
            CrossingClaimants = [],
            Opposite = [],
        };

    private static void AssertOpenOn(string[] told, LandingQuestion question)
    {
        GateResult result = LandingGate.Judge(question);
        Assert.Empty(result.Blocks);
        Assert.Equal(told, result.TrafficToTell);
        Assert.Null(result.ClosesAtSeconds);
    }

    private static void AssertOnly(GateBlock expected, LandingQuestion question)
    {
        GateResult result = LandingGate.Judge(question);
        Assert.Equal([expected], result.Blocks);
        Assert.Equal(expected.OpensAtSeconds, result.OpensAtSeconds);
        Assert.Null(result.ClosesAtSeconds);
        Assert.Empty(result.TrafficToTell);
    }
}
