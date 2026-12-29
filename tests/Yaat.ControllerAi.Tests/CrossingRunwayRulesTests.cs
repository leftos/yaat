using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// How traffic on a runway that crosses the departure's path closes the takeoff gate, by hand-written rows. The departure in position rolls
/// between 0 and 5 s after the clearance, from the hold short between 10 and 31 s, and is past the crossing after 40 s of roll.
/// </summary>
public class CrossingRunwayRulesTests
{
    private const double Now = 1000;
    private const string Other = "OTHER";

    private static readonly DepartureRow InPosition = new()
    {
        AircraftId = "DEPARTURE",
        HeldForRelease = false,
        SuperOrHeavyInMotion = false,
        CrossingLeft = false,
        InPosition = true,
        LiningUp = false,
        SecondsToBar = 0,
        SeparationAfterRoll = new SeparationAfterRoll(30, 35, 40),
    };

    private static readonly DepartureRow AtHoldShort = InPosition with { InPosition = false };

    /// <summary>An arrival with time and distance enough, whatever the departure, and no cut-off.</summary>
    private static readonly CrossingArrival FarOut = new(1000, 1000, 30, PassAfterRollSeconds: 40, CutoffNm: null);

    private static readonly GateBlock ArrivalBlock = new(GateBlockKind.IntersectingRunway, Other, "3-10-4.a", null);

    /// <summary>It must be out of the way 5 s before the earliest roll start, and the gate opens when it is.</summary>
    [Theory]
    [InlineData(true, -6.0, null)]
    [InlineData(true, -5.0, null)]
    [InlineData(true, -4.0, 1.0)]
    [InlineData(true, 20.0, 25.0)]
    [InlineData(false, 4.0, null)]
    [InlineData(false, 5.0, null)]
    [InlineData(false, 6.0, 1.0)]
    [InlineData(false, 20.0, 15.0)]
    public void AircraftAhead_ClosesUntilItIsReleasedFiveSecondsAhead(bool inPosition, double releasedInSeconds, double? waitSeconds)
    {
        foreach ((CrossingPrecedingKind kind, string rule) in PrecedingKinds())
        {
            TakeoffQuestion question = Question(inPosition ? InPosition : AtHoldShort, Ahead(kind, releasedInSeconds));
            if (waitSeconds is { } wait)
            {
                AssertOnly(new GateBlock(GateBlockKind.IntersectingRunway, Other, rule, Now + wait), question);
            }
            else
            {
                AssertOpenWithNoEnd(question);
            }
        }
    }

    [Fact]
    public void AircraftAheadThatNothingSaysWhenItIsReleased_ClosesWithNoOpeningTime()
    {
        foreach ((CrossingPrecedingKind kind, string rule) in PrecedingKinds())
        {
            AssertOnly(new GateBlock(GateBlockKind.IntersectingRunway, Other, rule, null), Question(InPosition, Ahead(kind, null)));
            AssertOnly(new GateBlock(GateBlockKind.IntersectingRunway, Other, rule, null), Question(AtHoldShort, Ahead(kind, null)));
        }
    }

    [Fact]
    public void AircraftThatIsNeitherAheadNorArrivingAndLeavesNoWake_LeavesTheGateOpen() =>
        AssertOpenWithNoEnd(Question(InPosition, new CrossingTrafficRow(Other, null, null, null)));

    /// <summary>The latest roll start, 40 s to be past the crossing and 10 s to spare.</summary>
    [Fact]
    public void Arrival_ClosesInsideTheTimeTheDepartureNeeds()
    {
        (DepartureRow Departure, double Needs)[] cases =
        [
            (InPosition, 55),
            (AtHoldShort, 81),
            (InPosition with { LiningUp = true }, 81),
            (AtHoldShort with { SecondsToBar = 20 }, 101),
        ];
        foreach ((DepartureRow departure, double needs) in cases)
        {
            AssertOnly(ArrivalBlock, Question(departure, Arriving(FarOut with { EarliestSeconds = needs - 1 })));
            Assert.Equal(Now, ClosesAt(Question(departure, Arriving(FarOut with { EarliestSeconds = needs }))));
            Assert.Equal(Now + 1, ClosesAt(Question(departure, Arriving(FarOut with { EarliestSeconds = needs + 1 }))));
        }
    }

    [Fact]
    public void ArrivalWithANumberNotKnown_Closes()
    {
        CrossingArrival[] unknown =
        [
            FarOut with
            {
                EarliestSeconds = null,
            },
            FarOut with
            {
                ThresholdSeconds = null,
            },
            FarOut with
            {
                ThresholdDistanceNm = null,
            },
            FarOut with
            {
                PassAfterRollSeconds = null,
            },
        ];

        Assert.All(unknown, arrival => AssertOnly(ArrivalBlock, Question(InPosition, Arriving(arrival))));
        AssertOnly(ArrivalBlock, Question(AtHoldShort with { SecondsToBar = null }, Arriving(FarOut)));
    }

    /// <summary>At 100 s a mile, a tenth of a mile outside the cut-off leaves 10 s to issue the clearance.</summary>
    [Theory]
    [InlineData(1.5, 1.4, null)]
    [InlineData(1.5, 1.5, 0.0)]
    [InlineData(1.5, 1.6, 10.0)]
    [InlineData(2.5, 2.4, null)]
    [InlineData(2.5, 2.5, 0.0)]
    [InlineData(2.5, 2.6, 10.0)]
    [InlineData(1.5, 0.0, null)]
    public void Cutoff_ClosesForAnArrivalInsideItAtTheClearance(double cutoffNm, double distanceNm, double? spareSeconds)
    {
        CrossingArrival arrival = FarOut with { ThresholdSeconds = 100 * distanceNm, ThresholdDistanceNm = distanceNm };
        Assert.Equal(Now + 945, ClosesAt(Question(InPosition, Arriving(arrival))));

        TakeoffQuestion question = Question(InPosition, Arriving(arrival with { CutoffNm = cutoffNm }));
        if (spareSeconds is { } spare)
        {
            Assert.Equal(Now + spare, ClosesAt(question), 6);
        }
        else
        {
            AssertOnly(ArrivalBlock, question);
        }
    }

    /// <summary>Outside the cut-off with too little time it is closed, and with little time to spare the time test ends first.</summary>
    [Fact]
    public void CutoffMet_LeavesTheTimeTest()
    {
        CrossingArrival arrival = FarOut with { ThresholdSeconds = 400, ThresholdDistanceNm = 4, CutoffNm = 1.5 };

        AssertOnly(ArrivalBlock, Question(InPosition, Arriving(arrival with { EarliestSeconds = 54 })));
        Assert.Equal(Now + 30, ClosesAt(Question(InPosition, Arriving(arrival with { EarliestSeconds = 85 }))));
    }

    [Theory]
    [InlineData(WakeCategory.A, WakeCategory.A, null)]
    [InlineData(WakeCategory.A, WakeCategory.B, 180.0)]
    [InlineData(WakeCategory.A, WakeCategory.I, 180.0)]
    [InlineData(WakeCategory.B, WakeCategory.A, null)]
    [InlineData(WakeCategory.B, WakeCategory.B, 120.0)]
    [InlineData(WakeCategory.B, WakeCategory.I, 120.0)]
    [InlineData(WakeCategory.C, WakeCategory.D, null)]
    [InlineData(WakeCategory.C, WakeCategory.E, 120.0)]
    [InlineData(WakeCategory.C, WakeCategory.I, 120.0)]
    [InlineData(WakeCategory.D, WakeCategory.A, null)]
    [InlineData(WakeCategory.D, WakeCategory.B, 120.0)]
    [InlineData(WakeCategory.D, WakeCategory.I, 120.0)]
    [InlineData(WakeCategory.E, WakeCategory.H, null)]
    [InlineData(WakeCategory.E, WakeCategory.I, 120.0)]
    [InlineData(WakeCategory.F, WakeCategory.I, null)]
    public void Wake_ClosesUntilTheIntervalHasRun(WakeCategory lead, WakeCategory follower, double? intervalSeconds)
    {
        if (intervalSeconds is not { } interval)
        {
            AssertOpenWithNoEnd(Question(InPosition, Trailing(new CrossingWake(lead, follower, Now, OnGroundAtCrossing: false))));
            AssertOpenWithNoEnd(Question(InPosition, Trailing(new CrossingWake(lead, follower, null, OnGroundAtCrossing: false))));
            return;
        }

        CrossingWake wake = new(lead, follower, Now - interval, OnGroundAtCrossing: false);
        AssertOpenWithNoEnd(Question(InPosition, Trailing(wake with { ClockStartedAtSeconds = Now - interval - 1 })));
        AssertOpenWithNoEnd(Question(InPosition, Trailing(wake)));
        AssertOnly(WakeBlock(Now + 1), Question(InPosition, Trailing(wake with { ClockStartedAtSeconds = Now - interval + 1 })));
        AssertOnly(WakeBlock(null), Question(InPosition, Trailing(wake with { ClockStartedAtSeconds = null })));
    }

    [Fact]
    public void WakeOfAnAircraftOnTheGroundAtTheCrossing_IsNotOwed()
    {
        CrossingWake wake = new(WakeCategory.A, WakeCategory.I, Now, OnGroundAtCrossing: true);

        AssertOpenWithNoEnd(Question(InPosition, Trailing(wake)));
        AssertOpenWithNoEnd(Question(InPosition, Trailing(wake with { ClockStartedAtSeconds = null })));
    }

    [Fact]
    public void AircraftAheadThatOwesWake_IsListedForBoth()
    {
        CrossingTrafficRow row = Ahead(CrossingPrecedingKind.Departure, 20) with
        {
            Wake = new CrossingWake(WakeCategory.B, WakeCategory.F, Now - 10, OnGroundAtCrossing: false),
        };

        GateResult result = TakeoffGate.Judge(Question(InPosition, row));

        Assert.Equal([WakeBlock(Now + 110), new GateBlock(GateBlockKind.IntersectingRunway, Other, "3-9-8.b.1", Now + 25)], result.Blocks);
        Assert.Equal(Now + 110, result.OpensAtSeconds);
    }

    /// <summary>An aircraft ahead that also arrives closes the gate once, by the arrival, which has no end, when both close it.</summary>
    [Fact]
    public void AircraftBothAheadAndArriving_IsListedOnce()
    {
        CrossingTrafficRow both = Ahead(CrossingPrecedingKind.Departure, 20) with { Arrival = FarOut with { EarliestSeconds = 1 } };

        AssertOnly(ArrivalBlock, Question(InPosition, both));
        AssertOnly(
            new GateBlock(GateBlockKind.IntersectingRunway, Other, "3-9-8.b.1", Now + 25),
            Question(InPosition, both with { Arrival = FarOut })
        );
    }

    [Fact]
    public void AircraftThatBlocksByItsUseOfTheRunwayOrItsClaim_IsListedForThatAndItsWakeOnly()
    {
        CrossingTrafficRow row = new(
            Other,
            new CrossingPreceding(CrossingPrecedingKind.Lander, null),
            FarOut with
            {
                EarliestSeconds = 1,
            },
            new CrossingWake(WakeCategory.B, WakeCategory.F, Now - 10, OnGroundAtCrossing: false)
        );
        TakeoffQuestion question = Question(InPosition, row);
        LeaderRow leader = Leaders.Row(Leaders.Wake(Other, WakeCategory.F)) with { UsesFromOtherEnd = OtherEndUse.SameRunway };
        SurfaceUse use = new(Other, SurfaceUseKind.OnSurface, TurningOff: false, ClearSeconds: null);

        AssertBlocks(question with { Leaders = [leader] }, new GateBlock(GateBlockKind.OppositeDirection, Other, "3-9-6.j", null));
        AssertBlocks(
            question with
            {
                Runway = question.Runway with { Surface = [use] },
            },
            new GateBlock(GateBlockKind.RunwayOccupied, Other, "3-9-6.b", null)
        );
        AssertBlocks(
            question with
            {
                Runway = question.Runway with { CrossingClaimants = [Other] },
            },
            new GateBlock(GateBlockKind.CrossingInProgress, Other, "3-1-3", null)
        );

        static void AssertBlocks(TakeoffQuestion asked, GateBlock byItsUse) =>
            Assert.Equivalent(new[] { byItsUse, WakeBlock(Now + 110) }, TakeoffGate.Judge(asked).Blocks, strict: true);
    }

    /// <summary>In position the lander's own block ends in 20 s; a crossing row blocks for 5 s longer than its release takes.</summary>
    [Theory]
    [InlineData(10.0, "3-9-6.b", 20.0)]
    [InlineData(15.0, "3-9-6.b", 20.0)]
    [InlineData(16.0, "3-9-8.b.2", 21.0)]
    [InlineData(null, "3-9-8.b.2", null)]
    public void AircraftThatBlocksByItsUseUntilATime_IsListedForTheBlockThatEndsLater(double? releasedInSeconds, string rule, double? waitSeconds)
    {
        TakeoffQuestion question = Question(InPosition, Ahead(CrossingPrecedingKind.Lander, releasedInSeconds));
        SurfaceUse lander = new(Other, SurfaceUseKind.LanderOnPavement, TurningOff: false, ClearSeconds: 20);

        GateResult result = TakeoffGate.Judge(question with { Runway = question.Runway with { Surface = [lander] } });

        GateBlock block = Assert.Single(result.Blocks);
        Assert.Equal((rule, Now + waitSeconds), (block.Rule, block.OpensAtSeconds));
    }

    /// <summary>The departure goes before it, so the wake it will leave is behind the departure.</summary>
    [Fact]
    public void WakeOfAnAircraftThatOnlyArrives_IsNotOwed()
    {
        CrossingWake wake = new(WakeCategory.A, WakeCategory.I, ClockStartedAtSeconds: null, OnGroundAtCrossing: false);
        CrossingTrafficRow heavy = Arriving(FarOut) with { Wake = wake };

        Assert.Equal(Now + 945, ClosesAt(Question(InPosition, heavy)));
        AssertOnly(ArrivalBlock, Question(InPosition, heavy with { Arrival = FarOut with { EarliestSeconds = 1 } }));
        AssertOnly(WakeBlock(null), Question(InPosition, heavy with { Ahead = new CrossingPreceding(CrossingPrecedingKind.Departure, -10) }));
    }

    /// <summary>An aircraft that went around or touched and went arrives again while the wake of that pass still counts.</summary>
    [Fact]
    public void WakeOfAnEarlierPassOfAnArrival_IsOwed()
    {
        CrossingWake wake = new(WakeCategory.E, WakeCategory.I, Now - 90, OnGroundAtCrossing: false);

        AssertOnly(WakeBlock(Now + 30), Question(InPosition, Arriving(FarOut) with { Wake = wake }));
        Assert.Equal(Now + 945, ClosesAt(Question(InPosition, Arriving(FarOut) with { Wake = wake with { ClockStartedAtSeconds = Now - 120 } })));
    }

    [Fact]
    public void ClosesAt_IsTheLeastSpareOfTheArrivalsToBothRunways()
    {
        TakeoffQuestion crossingFirst = Question(
            InPosition,
            Arriving(FarOut with { EarliestSeconds = 75 }) with
            {
                AircraftId = "A",
            },
            Arriving(FarOut with { EarliestSeconds = 65 }) with
            {
                AircraftId = "B",
            }
        );
        Assert.Equal(Now + 10, ClosesAt(crossingFirst));

        ArrivalRow own = new("C", RunwayCategory.III, EarliestSeconds: 60, DistanceNm: 5);
        Assert.Equal(Now + 5, ClosesAt(crossingFirst with { Runway = crossingFirst.Runway with { Arrivals = [own] } }));
        ArrivalRow later = own with { EarliestSeconds = 90 };
        Assert.Equal(Now + 10, ClosesAt(crossingFirst with { Runway = crossingFirst.Runway with { Arrivals = [later] } }));
    }

    /// <summary>From the hold short one that is out of the way in 4 s leaves the gate open, and is still traffic.</summary>
    [Fact]
    public void OpenGate_NamesTheTrafficToTell()
    {
        CrossingTrafficRow[] rows =
        [
            Arriving(FarOut) with
            {
                AircraftId = "A",
            },
            Ahead(CrossingPrecedingKind.Departure, 4) with
            {
                AircraftId = "B",
            },
            Ahead(CrossingPrecedingKind.Lander, 0) with
            {
                AircraftId = "C",
            },
            Ahead(CrossingPrecedingKind.Departure, -2) with
            {
                AircraftId = "D",
            },
            Ahead(CrossingPrecedingKind.Departure, -2) with
            {
                AircraftId = "E",
                Arrival = FarOut,
            },
            Trailing(new CrossingWake(WakeCategory.F, WakeCategory.F, Now, OnGroundAtCrossing: false)) with
            {
                AircraftId = "F",
            },
        ];

        GateResult result = TakeoffGate.Judge(Question(AtHoldShort, rows));

        Assert.True(result.IsOpen);
        Assert.Equal(["A", "B", "E"], result.TrafficToTell);
    }

    [Fact]
    public void AircraftThatIsOnlyThere_IsToldAboutAndHoldsNothingUp()
    {
        CrossingTrafficRow there = new(Other, null, null, null) { IsThere = true };

        AssertOpenWithNoEnd(Question(InPosition, there));
        Assert.Equal([Other], TakeoffGate.Judge(Question(InPosition, there)).TrafficToTell);
        Assert.Equal(
            [Other],
            TakeoffGate.Judge(Question(InPosition, Ahead(CrossingPrecedingKind.Lander, -10) with { IsThere = true })).TrafficToTell
        );
        Assert.Empty(TakeoffGate.Judge(Question(InPosition with { HeldForRelease = true }, there)).TrafficToTell);
    }

    [Fact]
    public void ClosedGate_NamesNoTrafficToTell()
    {
        TakeoffQuestion question = Question(AtHoldShort, Arriving(FarOut));
        Assert.Equal([Other], TakeoffGate.Judge(question).TrafficToTell);
        Assert.Empty(TakeoffGate.Judge(question with { Departure = AtHoldShort with { HeldForRelease = true } }).TrafficToTell);
    }

    [Fact]
    public void RowOfTheDepartureItself_IsRefusedByName()
    {
        TakeoffQuestion question = Question(InPosition, Arriving(FarOut) with { AircraftId = InPosition.AircraftId });

        ArgumentException refusal = Assert.Throws<ArgumentException>(() => TakeoffGate.Judge(question));
        Assert.Contains(InPosition.AircraftId, refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("B", "A")]
    [InlineData("A", "A")]
    public void RowsUnsortedOrRepeated_AreRefused(string first, string second) =>
        AssertRefused(Question(InPosition, Arriving(FarOut) with { AircraftId = first }, Arriving(FarOut) with { AircraftId = second }));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void NumberThatIsNotFinite_IsRefused(double number)
    {
        CrossingArrival[] arrivals =
        [
            FarOut with
            {
                EarliestSeconds = number,
            },
            FarOut with
            {
                ThresholdSeconds = number,
            },
            FarOut with
            {
                ThresholdDistanceNm = number,
            },
            FarOut with
            {
                PassAfterRollSeconds = number,
            },
            FarOut with
            {
                CutoffNm = number,
            },
        ];

        Assert.All(arrivals, arrival => AssertRefused(Question(InPosition, Arriving(arrival))));
        AssertRefused(Question(InPosition, Ahead(CrossingPrecedingKind.Lander, number)));
        AssertRefused(Question(InPosition, Trailing(new CrossingWake(WakeCategory.F, WakeCategory.F, number, OnGroundAtCrossing: false))));
    }

    private static IEnumerable<(CrossingPrecedingKind Kind, string Rule)> PrecedingKinds() =>
        [(CrossingPrecedingKind.Departure, "3-9-8.b.1"), (CrossingPrecedingKind.Lander, "3-9-8.b.2")];

    private static CrossingTrafficRow Ahead(CrossingPrecedingKind kind, double? releasedInSeconds) =>
        new(Other, new CrossingPreceding(kind, releasedInSeconds), Arrival: null, Wake: null);

    private static CrossingTrafficRow Arriving(CrossingArrival arrival) => new(Other, Ahead: null, arrival, Wake: null);

    private static CrossingTrafficRow Trailing(CrossingWake wake) => new(Other, Ahead: null, Arrival: null, wake);

    private static GateBlock WakeBlock(double? opensAt) => new(GateBlockKind.Wake, Other, "3-9-8.b.4", opensAt);

    private static TakeoffQuestion Question(DepartureRow departure, params CrossingTrafficRow[] crossing) =>
        new()
        {
            NowSeconds = Now,
            LagSeconds = 5,
            Departure = departure,
            Runway = new TakeoffRunway
            {
                End = "01L",
                ArrivalCutoffNm = null,
                Arrivals = [],
                Surface = [],
            },
            Leaders = [],
            Crossing = crossing,
        };

    private static double ClosesAt(TakeoffQuestion question)
    {
        GateResult result = TakeoffGate.Judge(question);
        Assert.Empty(result.Blocks);
        return result.ClosesAtSeconds ?? throw new InvalidOperationException("the open gate has no closing time");
    }

    private static void AssertOpenWithNoEnd(TakeoffQuestion question)
    {
        GateResult result = TakeoffGate.Judge(question);
        Assert.Empty(result.Blocks);
        Assert.Null(result.ClosesAtSeconds);
    }

    private static void AssertOnly(GateBlock expected, TakeoffQuestion question)
    {
        GateResult result = TakeoffGate.Judge(question);
        Assert.Equal([expected], result.Blocks);
        Assert.Equal(expected.OpensAtSeconds, result.OpensAtSeconds);
        Assert.Null(result.ClosesAtSeconds);
    }

    private static void AssertRefused(TakeoffQuestion question) => Assert.Throws<ArgumentException>(() => TakeoffGate.Judge(question));
}
