using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>
/// When a departure may be cleared for takeoff, by hand-written rows. The departure in position rolls at the latest 5 s after the
/// clearance, from the hold short 31 s; its separation from an arrival takes 30, 35 or 40 s of roll by the arrival's category.
/// </summary>
public class TakeoffGateTests
{
    private const double Now = 1000;
    private const string Other = "OTHER";

    /// <summary>The least time a category III arrival must be out: 5 s to the roll, 40 s of roll and 10 s to spare.</summary>
    private const double NeedsInPosition = 55;

    /// <summary>The same from the hold short, where lining up takes up to 26 s more.</summary>
    private const double NeedsFromHoldShort = 81;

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

    [Fact]
    public void EmptyRunway_IsOpenWithNoClosingTime()
    {
        GateResult result = TakeoffGate.Judge(Question(InPosition));

        Assert.True(result.IsOpen);
        Assert.Null(result.OpensAtSeconds);
        Assert.Null(result.ClosesAtSeconds);
    }

    [Fact]
    public void EachReasonInTheDepartureItself_ClosesWithNoOpeningTime()
    {
        AssertOnly(new GateBlock(GateBlockKind.HeldForRelease, null, "4-3-4", null), Question(AtHoldShort with { HeldForRelease = true }));
        AssertOnly(new GateBlock(GateBlockKind.HeavyInMotion, null, "3-9-6.c", null), Question(AtHoldShort with { SuperOrHeavyInMotion = true }));
        AssertOnly(new GateBlock(GateBlockKind.CrossingUnmade, null, "3-9-10.d", null), Question(AtHoldShort with { CrossingLeft = true }));
    }

    [Theory]
    [InlineData(SurfaceUseKind.LiningUp, GateBlockKind.LineUpOperation, "3-9-6.a")]
    [InlineData(SurfaceUseKind.LanderOnPavement, GateBlockKind.RunwayOccupied, "3-9-6.b")]
    [InlineData(SurfaceUseKind.LanderOffPavement, GateBlockKind.RunwayFouled, "3-9-6.b")]
    [InlineData(SurfaceUseKind.OnSurface, GateBlockKind.RunwayOccupied, "3-9-6.b")]
    [InlineData(SurfaceUseKind.Fouling, GateBlockKind.RunwayFouled, "3-9-6.b")]
    [InlineData(SurfaceUseKind.Crossing, GateBlockKind.CrossingInProgress, "3-1-3")]
    public void EachUseOfTheSurface_ClosesWithNoOpeningTime(SurfaceUseKind kind, GateBlockKind blocks, string rule)
    {
        var use = new SurfaceUse(Other, kind, TurningOff: true, ClearSeconds: null);

        AssertOnly(new GateBlock(blocks, Other, rule, null), Question(InPosition, use));
        AssertOnly(new GateBlock(blocks, Other, rule, null), Question(AtHoldShort, use));
    }

    /// <summary>Only a lander's clear time is read: nothing says when any other aircraft has gone.</summary>
    [Theory]
    [InlineData(SurfaceUseKind.LiningUp)]
    [InlineData(SurfaceUseKind.OnSurface)]
    [InlineData(SurfaceUseKind.Fouling)]
    [InlineData(SurfaceUseKind.Crossing)]
    public void ClearTimeOfAnAircraftThatHasNotLanded_IsNotRead(SurfaceUseKind kind)
    {
        GateResult result = TakeoffGate.Judge(Question(AtHoldShort, new SurfaceUse(Other, kind, TurningOff: true, ClearSeconds: 1)));

        Assert.Null(Assert.Single(result.Blocks).OpensAtSeconds);
    }

    /// <summary>The roll starts 10 s after the clearance at the earliest, and the lander must be clear 5 s before that.</summary>
    [Theory]
    [InlineData(0, null)]
    [InlineData(5, null)]
    [InlineData(5.5, 0.5)]
    [InlineData(20, 15.0)]
    public void LanderTurningOff_FromTheHoldShort_ClosesUntilItIsClearFiveSecondsAhead(double clearSeconds, double? waitSeconds)
    {
        foreach ((SurfaceUseKind kind, GateBlockKind blocks) in LanderKinds())
        {
            TakeoffQuestion question = Question(AtHoldShort, new SurfaceUse(Other, kind, TurningOff: true, clearSeconds));
            if (waitSeconds is { } wait)
            {
                AssertOnly(new GateBlock(blocks, Other, "3-9-6.b", Now + wait), question);
            }
            else
            {
                Assert.True(TakeoffGate.Judge(question).IsOpen);
            }
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(20)]
    public void LanderTurningOff_InPosition_ClosesUntilItIsClear(double clearSeconds)
    {
        foreach ((SurfaceUseKind kind, GateBlockKind blocks) in LanderKinds())
        {
            AssertOnly(
                new GateBlock(blocks, Other, "3-9-6.b", Now + clearSeconds),
                Question(InPosition, new SurfaceUse(Other, kind, TurningOff: true, clearSeconds))
            );
        }
    }

    /// <summary>It may roll on to a later exit, so its clear time only dates the opening, now at the earliest.</summary>
    [Theory]
    [InlineData(3, 0)]
    [InlineData(20, 15)]
    public void LanderStillRolling_ClosesFromTheHoldShortHoweverSoonItIsClear(double clearSeconds, double waitSeconds) =>
        AssertOnly(
            new GateBlock(GateBlockKind.RunwayOccupied, Other, "3-9-6.b", Now + waitSeconds),
            Question(AtHoldShort, new SurfaceUse(Other, SurfaceUseKind.LanderOnPavement, TurningOff: false, clearSeconds))
        );

    [Fact]
    public void Arrival_InPosition_ClosesInsideTheTimeTheDepartureNeeds()
    {
        AssertOnly(ArrivalBlock(Other), Question(InPosition, Arrival(Other, NeedsInPosition - 0.5)));
        Assert.Equal(Now, ClosesAt(Question(InPosition, Arrival(Other, NeedsInPosition))));
        Assert.Equal(Now + 7, ClosesAt(Question(InPosition, Arrival(Other, NeedsInPosition + 7))));
    }

    [Fact]
    public void Arrival_FromTheHoldShortOrStillLiningUp_CountsTheLineUp()
    {
        foreach (DepartureRow departure in new[] { AtHoldShort, InPosition with { LiningUp = true } })
        {
            AssertOnly(ArrivalBlock(Other), Question(departure, Arrival(Other, NeedsFromHoldShort - 0.5)));
            Assert.Equal(Now, ClosesAt(Question(departure, Arrival(Other, NeedsFromHoldShort))));
        }
    }

    [Fact]
    public void Arrival_BehindADepartureStillTaxiing_CountsTheTaxi()
    {
        DepartureRow taxiing = AtHoldShort with { SecondsToBar = 20 };

        AssertOnly(ArrivalBlock(Other), Question(taxiing, Arrival(Other, NeedsFromHoldShort + 19.5)));
        Assert.Equal(Now, ClosesAt(Question(taxiing, Arrival(Other, NeedsFromHoldShort + 20))));
    }

    [Theory]
    [InlineData(RunwayCategory.I, 45)]
    [InlineData(RunwayCategory.II, 50)]
    [InlineData(RunwayCategory.III, 55)]
    public void Arrival_IsJudgedByTheSeparationOfItsOwnCategory(RunwayCategory category, double needsSeconds)
    {
        AssertOnly(ArrivalBlock(Other), Question(InPosition, Arrival(Other, needsSeconds - 0.5) with { Category = category }));
        Assert.Equal(Now, ClosesAt(Question(InPosition, Arrival(Other, needsSeconds) with { Category = category })));
    }

    /// <summary>At 100 s for 4 NM a cut-off of 2 NM is reached in 50 s: 45 s after the latest roll start, as is the time test.</summary>
    [Theory]
    [InlineData(RunwayCategory.III, 2.0, 45.0)]
    [InlineData(RunwayCategory.III, 3.5, 7.5)]
    [InlineData(RunwayCategory.III, 1.0, 45.0)]
    [InlineData(RunwayCategory.III, 3.9, null)]
    [InlineData(RunwayCategory.II, 3.9, 50.0)]
    [InlineData(RunwayCategory.I, 3.9, 55.0)]
    [InlineData(RunwayCategory.III, null, 45.0)]
    public void CutoffDistance_BindsACategoryIiiArrivalOnly(RunwayCategory category, double? cutoffNm, double? spareSeconds)
    {
        TakeoffQuestion question = Question(InPosition, new ArrivalRow(Other, category, EarliestSeconds: 100, DistanceNm: 4));
        question = question with { Runway = question.Runway with { ArrivalCutoffNm = cutoffNm } };

        if (spareSeconds is { } spare)
        {
            Assert.Equal(Now + spare, ClosesAt(question), 6);
        }
        else
        {
            AssertOnly(ArrivalBlock(Other), question);
        }
    }

    [Fact]
    public void ArrivalOverTheThreshold_WithACutoff_Closes()
    {
        TakeoffQuestion question = Question(InPosition, new ArrivalRow(Other, RunwayCategory.III, EarliestSeconds: 0, DistanceNm: 0));

        AssertOnly(ArrivalBlock(Other), question with { Runway = question.Runway with { ArrivalCutoffNm = 2 } });
    }

    [Fact]
    public void WayToTheRunwayNotKnown_ClosesForAnyArrivalAndForNothingElse()
    {
        DepartureRow lost = AtHoldShort with { SecondsToBar = null };

        AssertOnly(ArrivalBlock(Other), Question(lost, Arrival(Other, 100_000)));
        Assert.True(TakeoffGate.Judge(Question(lost)).IsOpen);
    }

    [Fact]
    public void ArrivalWhoseTimeOrDistanceIsNotKnown_Closes()
    {
        AssertOnly(ArrivalBlock(Other), Question(InPosition, Arrival(Other, 1000) with { EarliestSeconds = null }));
        AssertOnly(ArrivalBlock(Other), Question(InPosition, Arrival(Other, 1000) with { DistanceNm = null }));
    }

    [Fact]
    public void SeparationNeverReached_ClosesForAnArrivalOfThatCategoryOnly()
    {
        DepartureRow slow = InPosition with { SeparationAfterRoll = new SeparationAfterRoll(30, 35, null) };

        AssertOnly(ArrivalBlock(Other), Question(slow, Arrival(Other, 1000)));
        Assert.True(TakeoffGate.Judge(Question(slow, Arrival(Other, 1000) with { Category = RunwayCategory.II })).IsOpen);
    }

    [Fact]
    public void ArrivalThatBlocksByItsUseWithNoOpeningTime_IsNotListedTwice()
    {
        var opposite = new GateBlock(GateBlockKind.OppositeDirection, Other, "3-9-6.j", null);

        LeaderRow leader = Leaders.Row(Leaders.Wake(Other, WakeCategory.B)) with { UsesFromOtherEnd = OtherEndUse.SameRunway };
        AssertOnly(opposite, Question(InPosition, Arrival(Other, 1)) with { Leaders = [leader] });

        TakeoffQuestion onSurface = Question(InPosition, new SurfaceUse(Other, SurfaceUseKind.OnSurface, TurningOff: false, ClearSeconds: null));
        AssertOnly(
            new GateBlock(GateBlockKind.RunwayOccupied, Other, "3-9-6.b", null),
            onSurface with
            {
                Runway = onSurface.Runway with { Arrivals = [Arrival(Other, 1)] },
            }
        );
    }

    [Fact]
    public void ArrivalThatBlocksByItsUseUntilATime_IsListedForBoth()
    {
        GateBlock opposite = new(GateBlockKind.OppositeDirection, Other, "3-9-6.j", Now + 60);
        LeaderRow leader = Leaders.Row(Leaders.Wake(Other, WakeCategory.B) with { Departed = Leaders.FromOtherEnd(Leaders.Same, Now - 120) });
        GateResult result = TakeoffGate.Judge(Question(InPosition, Arrival(Other, 1)) with { Leaders = [leader] });

        Assert.Equal([opposite, ArrivalBlock(Other)], result.Blocks);
    }

    [Fact]
    public void ArrivalThatOwesWakeWithNoOpeningTime_IsListedForBoth()
    {
        GateBlock wake = new(GateBlockKind.Wake, Other, "3-9-7.a.3", null);
        LeaderRow leader = Leaders.Row(Leaders.Wake(Other, WakeCategory.B) with { Departed = Leaders.Rolled(Leaders.Same, null, null) });
        GateResult result = TakeoffGate.Judge(Question(InPosition, Arrival(Other, 1)) with { Leaders = [leader] });

        Assert.Equal([wake, ArrivalBlock(Other)], result.Blocks);
    }

    [Fact]
    public void ClosesAt_IsTheLeastSpareOfTheArrivals()
    {
        TakeoffQuestion question = Question(InPosition, Arrival("A", NeedsInPosition + 90), Arrival("B", NeedsInPosition + 30), Arrival("C", 400));

        Assert.Equal(Now + 30, ClosesAt(question));
    }

    [Fact]
    public void OpensAt_IsTheLatestOfTheBlocks_AndUnknownWithOneUnknown()
    {
        LeaderWake wake = Leaders.Wake("A", WakeCategory.B) with { Departed = Leaders.Rolled(Leaders.Same, Now - 40, null) };
        LeaderRow leader = Leaders.Row(wake) with { Ahead = new LeaderSpacing(15) };
        LeaderRow untimed = leader with { Wake = wake with { Departed = Leaders.Rolled(Leaders.Same, null, null) } };
        TakeoffQuestion question = Question(InPosition) with { Leaders = [leader] };

        Assert.Equal(Now + 80, TakeoffGate.Judge(question).OpensAtSeconds);
        Assert.Null(TakeoffGate.Judge(question with { Leaders = [untimed] }).OpensAtSeconds);
        Assert.Null(TakeoffGate.Judge(question).ClosesAtSeconds);
    }

    [Fact]
    public void Blocks_AreListedByKindThenAircraft_WhateverOrderTheHostFoundTheAircraftIn()
    {
        GateBlock[] expected =
        [
            new(GateBlockKind.HeldForRelease, null, "4-3-4", null),
            new(GateBlockKind.HeavyInMotion, null, "3-9-6.c", null),
            new(GateBlockKind.RunwayOccupied, "G", "3-9-6.b", null),
            new(GateBlockKind.RunwayFouled, "F", "3-9-6.b", null),
            new(GateBlockKind.PrecedingDeparture, "E", "3-9-6.a", Now + 9),
            new(GateBlockKind.Wake, "E", "3-9-6.f", Now + 90),
            new(GateBlockKind.IntersectionDeparture, "D", "3-9-7.a.3", null),
            new(GateBlockKind.OppositeDirection, "C", "3-9-6.j", null),
            new(GateBlockKind.Arrival, "A", "3-10-3.a.2", null),
            new(GateBlockKind.Arrival, "B", "3-10-3.a.2", null),
            new(GateBlockKind.CrossingUnmade, null, "3-9-10.d", null),
            new(GateBlockKind.CrossingInProgress, "H", "3-1-3", null),
            new(GateBlockKind.LineUpOperation, "I", "3-9-6.a", null),
        ];
        DepartureRow departure = AtHoldShort with { HeldForRelease = true, SuperOrHeavyInMotion = true, CrossingLeft = true };
        ArrivalRow[] arrivals = [Arrival("A", 1), Arrival("B", 2)];
        SurfaceUse[] surface =
        [
            new("F", SurfaceUseKind.Fouling, false, null),
            new("G", SurfaceUseKind.OnSurface, false, null),
            new("H", SurfaceUseKind.Crossing, false, null),
            new("I", SurfaceUseKind.LiningUp, false, null),
        ];
        LeaderWake fromIntersection = Leaders.Wake("D", WakeCategory.B) with { FromIntersection = true };
        LeaderRow[] leaders =
        [
            Leaders.Row(Leaders.Wake("C", WakeCategory.B)) with
            {
                UsesFromOtherEnd = OtherEndUse.SameRunway,
            },
            Leaders.Row(fromIntersection with { Departed = Leaders.Rolled(Leaders.SameApart, Now - 100, null) }),
            Leaders.Row(Leaders.Wake("E", WakeCategory.B) with { Departed = Leaders.Rolled(Leaders.Same, Now - 30, null) }) with
            {
                Ahead = new LeaderSpacing(14),
            },
        ];
        for (int turn = 0; turn < 4; turn++)
        {
            TakeoffQuestion question = Question(departure) with
            {
                Runway = new TakeoffRunway
                {
                    End = "28R",
                    ArrivalCutoffNm = null,
                    Arrivals = [.. Turned(arrivals, turn).OrderBy(row => row.AircraftId, StringComparer.Ordinal)],
                    Surface = [.. Turned(surface, turn).OrderBy(row => row.AircraftId, StringComparer.Ordinal)],
                },
                Leaders = [.. Turned(leaders, turn).OrderBy(row => row.AircraftId, StringComparer.Ordinal)],
            };

            Assert.Equal(expected, TakeoffGate.Judge(question).Blocks);
        }
    }

    [Fact]
    public void DepartureWithItsOwnLiningUpRow_IsOpen()
    {
        var own = new SurfaceUse(InPosition.AircraftId, SurfaceUseKind.LiningUp, TurningOff: false, ClearSeconds: null);

        Assert.True(TakeoffGate.Judge(Question(InPosition with { LiningUp = true }, own)).IsOpen);
    }

    [Fact]
    public void ArrivalRowOfTheDepartureItself_IsIgnored()
    {
        GateResult result = TakeoffGate.Judge(Question(InPosition, Arrival(InPosition.AircraftId, 1)));

        Assert.True(result.IsOpen);
        Assert.Null(result.ClosesAtSeconds);
    }

    [Fact]
    public void LeaderThatIsTheDepartureItself_IsRefusedByName()
    {
        TakeoffQuestion question = Question(InPosition) with { Leaders = [Leaders.Row(Leaders.Wake(InPosition.AircraftId, WakeCategory.B))] };

        ArgumentException refusal = Assert.Throws<ArgumentException>(() => TakeoffGate.Judge(question));
        Assert.Contains(InPosition.AircraftId, refusal.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("B", "A")]
    [InlineData("A", "A")]
    public void ListThatIsUnsortedOrRepeatsAnAircraft_IsRefused(string first, string second)
    {
        TakeoffQuestion empty = Question(InPosition);
        AssertRefused(Question(InPosition, Arrival(first, 500), Arrival(second, 500)));
        AssertRefused(Question(InPosition, Crossing(first), Crossing(second)));
        AssertRefused(empty with { Leaders = [Leader(first), Leader(second)] });

        static LeaderRow Leader(string id) => Leaders.Row(Leaders.Wake(id, WakeCategory.B));
        static SurfaceUse Crossing(string id) => new(id, SurfaceUseKind.Crossing, TurningOff: false, ClearSeconds: null);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void NumberThatIsNotFinite_IsRefused(double number)
    {
        TakeoffQuestion empty = Question(InPosition);
        AssertRefused(empty with { NowSeconds = number });
        AssertRefused(empty with { LagSeconds = number });
        AssertRefused(empty with { Runway = empty.Runway with { ArrivalCutoffNm = number } });
        LeaderWake wake = Leaders.Wake(Other, WakeCategory.B);
        LeaderRow leader = Leaders.Row(wake);
        AssertRefused(empty with { Leaders = [leader with { Ahead = new LeaderSpacing(number) }] });
        AssertRefused(empty with { Leaders = [Leaders.Row(wake with { Awaited = Leaders.Parallel(number) })] });
        AssertRefused(empty with { Leaders = [Leaders.Row(wake with { AwaitedFromOtherEnd = Leaders.Parallel(number) })] });
        AssertRefused(empty with { Leaders = [Leaders.Row(wake with { Departed = Leaders.Rolled(Leaders.Parallel(number), 0, 0) })] });
        AssertRefused(empty with { Leaders = [Leaders.Row(wake with { Departed = Leaders.Rolled(Leaders.Same, number, 0) })] });
        AssertRefused(empty with { Leaders = [Leaders.Row(wake with { Departed = Leaders.Rolled(Leaders.Same, 0, number) })] });
        AssertRefused(Question(InPosition with { SecondsToBar = number }));
        AssertRefused(Question(InPosition with { SeparationAfterRoll = new SeparationAfterRoll(number, 35, 40) }));
        AssertRefused(Question(InPosition with { SeparationAfterRoll = new SeparationAfterRoll(30, number, 40) }));
        AssertRefused(Question(InPosition with { SeparationAfterRoll = new SeparationAfterRoll(30, 35, number) }));
        AssertRefused(Question(InPosition, Arrival(Other, number)));
        AssertRefused(Question(InPosition, Arrival(Other, 500) with { DistanceNm = number }));
        AssertRefused(Question(InPosition, new SurfaceUse(Other, SurfaceUseKind.LanderOnPavement, TurningOff: true, number)));
    }

    private static IEnumerable<(SurfaceUseKind Kind, GateBlockKind Blocks)> LanderKinds() =>
        [(SurfaceUseKind.LanderOnPavement, GateBlockKind.RunwayOccupied), (SurfaceUseKind.LanderOffPavement, GateBlockKind.RunwayFouled)];

    /// <summary>The rows in another order: the first <paramref name="turn"/> of them moved to the end, every other time back to front.</summary>
    private static IEnumerable<T> Turned<T>(IReadOnlyList<T> rows, int turn)
    {
        int start = turn % rows.Count;
        IEnumerable<T> turned = rows.Skip(start).Concat(rows.Take(start));
        return (turn % 2 == 0) ? turned : turned.Reverse();
    }

    private static ArrivalRow Arrival(string id, double seconds) => new(id, RunwayCategory.III, seconds, DistanceNm: 5);

    private static GateBlock ArrivalBlock(string id) => new(GateBlockKind.Arrival, id, "3-10-3.a.2", null);

    private static TakeoffQuestion Question(DepartureRow departure, params ArrivalRow[] arrivals) => Question(departure, arrivals, []);

    private static TakeoffQuestion Question(DepartureRow departure, SurfaceUse first, params SurfaceUse[] more) =>
        Question(departure, [], [first, .. more]);

    private static TakeoffQuestion Question(DepartureRow departure, IReadOnlyList<ArrivalRow> arrivals, IReadOnlyList<SurfaceUse> surface) =>
        new()
        {
            NowSeconds = Now,
            LagSeconds = 5,
            Departure = departure,
            Runway = new TakeoffRunway
            {
                End = "28R",
                ArrivalCutoffNm = null,
                Arrivals = arrivals,
                Surface = surface,
            },
            Leaders = [],
        };

    private static double ClosesAt(TakeoffQuestion question)
    {
        GateResult result = TakeoffGate.Judge(question);
        Assert.Empty(result.Blocks);
        return result.ClosesAtSeconds ?? throw new InvalidOperationException("the open gate has no closing time");
    }

    private static void AssertOnly(GateBlock expected, TakeoffQuestion question)
    {
        GateResult result = TakeoffGate.Judge(question);
        Assert.Equal([expected], result.Blocks);
        Assert.False(result.IsOpen);
        Assert.Equal(expected.OpensAtSeconds, result.OpensAtSeconds);
        Assert.Null(result.ClosesAtSeconds);
    }

    private static void AssertRefused(TakeoffQuestion question) => Assert.Throws<ArgumentException>(() => TakeoffGate.Judge(question));
}
