using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>What a departure waits for behind one leader, by hand-written rows: spacing, wake turbulence and use from the other end.</summary>
public class LeaderRulesTests
{
    private const double Now = 1000;
    private const string Leader = "LEADER";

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

    /// <summary>The distance must exist 5 s before the earliest roll: 5 s ago for one in position, in 5 s from the hold short.</summary>
    [Theory]
    [InlineData(true, -5, null)]
    [InlineData(true, -4.5, 0.5)]
    [InlineData(true, 0, 5.0)]
    [InlineData(false, 0, null)]
    [InlineData(false, 5, null)]
    [InlineData(false, 5.5, 0.5)]
    [InlineData(false, 20, 15.0)]
    public void DepartureAhead_ClosesUntilItsDistanceExistsFiveSecondsBeforeTheRoll(bool inPosition, double distanceSeconds, double? waitSeconds)
    {
        LeaderRow row = Leaders.Row(Leaders.Wake(Leader, WakeCategory.F)) with { Ahead = new LeaderSpacing(distanceSeconds) };
        GateBlock[] expected = waitSeconds is { } wait ? [new(GateBlockKind.PrecedingDeparture, Leader, "3-9-6.a", Now + wait)] : [];

        Assert.Equal(expected, Judge(row, InPosition with { InPosition = inPosition }));
    }

    [Fact]
    public void DepartureAheadWhoseDistanceNothingDates_ClosesWithNoOpeningTime()
    {
        LeaderRow row = Leaders.Row(Leaders.Wake(Leader, WakeCategory.F)) with { Ahead = new LeaderSpacing(null) };

        Assert.Equal([new GateBlock(GateBlockKind.PrecedingDeparture, Leader, "3-9-6.a", null)], Judge(row, InPosition));
    }

    /// <summary>
    /// Each category pair waits its table interval from the lead's roll, and a minute more from the liftoff of one going the other way.
    /// </summary>
    [Fact]
    public void EveryCategoryPair_WaitsItsTableInterval()
    {
        for (WakeCategory lead = WakeCategory.A; lead <= WakeCategory.I; lead++)
        {
            for (WakeCategory follower = WakeCategory.A; follower <= WakeCategory.I; follower++)
            {
                WakeInterval? table = WakeIntervals.BehindDeparture(lead, follower, asOneRunway: true);
                LeaderWake wake = Leaders.Wake(Leader, lead) with { DepartureCategory = follower };
                bool behindE = lead == WakeCategory.E;

                Assert.Equal(
                    table is null ? null : Wake(behindE ? "3-9-6.g.1" : "3-9-6.f", Now + table.Seconds),
                    DepartureWake.BlockBehind(wake with { Departed = Leaders.Rolled(Leaders.Same, Now, Now + 30) }, Now)
                );
                // 700 ft or more apart with paths that do not cross, a category I owes nothing behind an E from the other end.
                bool noneFromOtherEnd = (table is null) || (behindE && (follower == WakeCategory.I));
                Assert.Equal(
                    noneFromOtherEnd ? null : Opposite(behindE ? "3-9-6.k" : "3-9-6.j", Now + table!.Seconds + 60),
                    OppositeDirection.WakeBlockBy(
                        wake with
                        {
                            Departed = Leaders.FromOtherEnd(Leaders.Parallel(1000), Now),
                        },
                        JudgedOperation.Takeoff,
                        Now
                    )
                );
            }
        }
    }

    [Fact]
    public void WakeInterval_EndsOnItsLastSecond()
    {
        LeaderWake sameWay = Leaders.Wake(Leader, WakeCategory.B) with { Departed = Leaders.Rolled(Leaders.Same, Now, null) };
        LeaderWake otherWay = sameWay with { Departed = Leaders.FromOtherEnd(Leaders.Same, Now) };

        Assert.NotNull(DepartureWake.BlockBehind(sameWay, Now + 119.5));
        Assert.Null(DepartureWake.BlockBehind(sameWay, Now + 120));
        Assert.NotNull(OppositeDirection.WakeBlockBy(otherWay, JudgedOperation.Takeoff, Now + 179.5));
        Assert.Null(OppositeDirection.WakeBlockBy(otherWay, JudgedOperation.Takeoff, Now + 180));
    }

    /// <summary>The spacing of the centrelines, with the rolls starting abeam: 3-9-6.f to .h on both sides of 700 and 2,500 ft.</summary>
    [Theory]
    [InlineData(WakeCategory.E, WakeCategory.I, 699.9, false, "3-9-6.g.1")]
    [InlineData(WakeCategory.E, WakeCategory.I, 699.9, true, "3-9-6.g.1")]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, false, null)]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, true, "3-9-6.g.2")]
    [InlineData(WakeCategory.E, WakeCategory.I, 2500, false, null)]
    [InlineData(WakeCategory.E, WakeCategory.I, 2500, true, "3-9-6.g.2")]
    [InlineData(WakeCategory.E, WakeCategory.H, 100, true, null)]
    [InlineData(WakeCategory.B, WakeCategory.F, 2499.9, false, "3-9-6.f")]
    [InlineData(WakeCategory.B, WakeCategory.F, 2499.9, true, "3-9-6.f")]
    [InlineData(WakeCategory.B, WakeCategory.F, 2500, false, null)]
    [InlineData(WakeCategory.B, WakeCategory.F, 2500, true, "3-9-6.h")]
    public void ParallelAbeam_OwesFromTheRoll(WakeCategory lead, WakeCategory follower, double feet, bool cross, string? rule)
    {
        LeaderRunway runway = Leaders.Parallel(feet) with { PathsCross = cross };
        LeaderWake wake = Leaders.Wake(Leader, lead) with { DepartureCategory = follower, Departed = Leaders.Rolled(runway, Now, Now + 30) };

        Assert.Equal(rule is null ? null : Wake(rule, Now + 120), DepartureWake.BlockBehind(wake, Now));
    }

    /// <summary>Thresholds offset and rolls starting apart: 3-9-7.a runs from the liftoff, a minute longer, wherever it applies.</summary>
    [Theory]
    [InlineData(WakeCategory.B, WakeCategory.F, 2499.9, false, false, "3-9-7.a.3")]
    [InlineData(WakeCategory.B, WakeCategory.F, 2500, true, false, "3-9-6.h")]
    [InlineData(WakeCategory.B, WakeCategory.F, 2500, true, true, "3-9-6.h")]
    [InlineData(WakeCategory.B, WakeCategory.F, 2500, false, true, null)]
    [InlineData(WakeCategory.E, WakeCategory.I, 699.9, false, false, "3-9-6.g.1")]
    [InlineData(WakeCategory.E, WakeCategory.I, 699.9, false, true, "3-9-7.a.2")]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, true, false, "3-9-6.g.2")]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, false, true, null)]
    [InlineData(WakeCategory.E, WakeCategory.I, 2500, true, false, "3-9-6.g.2")]
    [InlineData(WakeCategory.F, WakeCategory.I, 100, true, true, null)]
    public void ParallelWithStartsApart_OwesFromTheLiftoffWhereAnIntersectionCounts(
        WakeCategory lead,
        WakeCategory follower,
        double feet,
        bool cross,
        bool fromIntersection,
        string? rule
    )
    {
        LeaderRunway runway = Leaders.Parallel(feet) with { PathsCross = cross, StartsApart = true, ThresholdsOffset = true };
        LeaderWake wake = Leaders.Wake(Leader, lead) with
        {
            DepartureCategory = follower,
            FromIntersection = fromIntersection,
            Departed = Leaders.Rolled(runway, Now, Now + 30),
        };
        double opensAt = (rule?.StartsWith("3-9-7", StringComparison.Ordinal) == true) ? Now + 30 + 180 : Now + 120;

        Assert.Equal(rule is null ? null : Wake(rule, opensAt), DepartureWake.BlockBehind(wake, Now));
    }

    [Theory]
    [InlineData(WakeCategory.B, WakeCategory.F, "3-9-7.a.3")]
    [InlineData(WakeCategory.E, WakeCategory.I, "3-9-7.a.2")]
    [InlineData(WakeCategory.F, WakeCategory.I, "3-9-7.a.1")]
    [InlineData(WakeCategory.G, WakeCategory.I, "3-9-7.a.1")]
    [InlineData(WakeCategory.H, WakeCategory.I, "3-9-7.a.1")]
    [InlineData(WakeCategory.I, WakeCategory.I, null)]
    [InlineData(WakeCategory.F, WakeCategory.H, null)]
    public void IntersectionOfTheSameRunway_OwesFromTheLiftoff(WakeCategory lead, WakeCategory follower, string? rule)
    {
        LeaderWake wake = Leaders.Wake(Leader, lead) with
        {
            DepartureCategory = follower,
            FromIntersection = true,
            Departed = Leaders.Rolled(Leaders.SameApart, Now - 30, Now),
        };
        GateBlock? expected = rule is null ? null : new GateBlock(GateBlockKind.IntersectionDeparture, Leader, rule, Now + 180);

        Assert.Equal(expected, DepartureWake.BlockBehind(wake, Now));
        Assert.Equal(
            expected is null ? null : expected with { OpensAtSeconds = null },
            DepartureWake.BlockBehind(wake with { Departed = Leaders.Rolled(Leaders.SameApart, Now - 30, null) }, Now)
        );
    }

    /// <summary>Neither the leader's intersection nor one they share makes an intersection departure of it.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void SameRunway_OwesFromTheRollUnlessBothHold(bool fromIntersection, bool startsApart)
    {
        LeaderWake wake = Leaders.Wake(Leader, WakeCategory.B) with
        {
            FromIntersection = fromIntersection,
            Departed = Leaders.Rolled(Leaders.Same with { StartsApart = startsApart }, Now, Now + 30),
        };

        Assert.Equal(Wake("3-9-6.f", Now + 120), DepartureWake.BlockBehind(wake, Now));
    }

    /// <summary>At full length behind a leader that made no roll, the full-length interval runs from its liftoff.</summary>
    [Theory]
    [InlineData(WakeCategory.B, WakeCategory.F, true, "3-9-6.f")]
    [InlineData(WakeCategory.B, WakeCategory.F, false, "3-9-6.f")]
    [InlineData(WakeCategory.E, WakeCategory.I, true, "3-9-6.g.1")]
    [InlineData(WakeCategory.E, WakeCategory.I, false, null)]
    [InlineData(WakeCategory.F, WakeCategory.I, true, null)]
    [InlineData(WakeCategory.F, WakeCategory.I, false, null)]
    public void LeaderThatMadeNoRoll_IsTimedFromItsLiftoff(WakeCategory lead, WakeCategory follower, bool samePavement, string? rule)
    {
        LeaderRunway runway = samePavement ? Leaders.Same : Leaders.Parallel(1000);
        LeaderWake wake = Leaders.Wake(Leader, lead) with { DepartureCategory = follower, Departed = Leaders.Rolled(runway, null, Now) };

        Assert.Equal(rule is null ? null : Wake(rule, Now + 120), DepartureWake.BlockBehind(wake, Now));
        Assert.Equal(
            rule is null ? null : Wake(rule, null),
            DepartureWake.BlockBehind(wake with { Departed = Leaders.Rolled(runway, null, null) }, Now)
        );
    }

    /// <summary>
    /// When the intersection interval is owed, by the runways (0 ft for the departure's own), where the departure starts, the thresholds,
    /// the two starts and whether the leader rolled. It runs from the liftoff; the full-length one from the roll, or with none made from
    /// the liftoff.
    /// </summary>
    [Theory]
    [InlineData(WakeCategory.B, WakeCategory.F, 0, false, false, false, false, false, "3-9-6.f", 120)]
    [InlineData(WakeCategory.B, WakeCategory.F, 0, true, false, true, false, false, "3-9-7.a.3", 180)]
    [InlineData(WakeCategory.F, WakeCategory.I, 0, false, false, false, false, false, null, 0)]
    [InlineData(WakeCategory.F, WakeCategory.I, 0, true, false, true, false, false, "3-9-7.a.1", 180)]
    [InlineData(WakeCategory.E, WakeCategory.I, 0, false, false, false, false, false, "3-9-6.g.1", 120)]
    [InlineData(WakeCategory.A, WakeCategory.B, 0, false, false, false, false, false, "3-9-6.f", 180)]
    [InlineData(WakeCategory.B, WakeCategory.F, 1000, false, false, true, false, true, "3-9-6.f", 120)]
    [InlineData(WakeCategory.B, WakeCategory.F, 1000, true, false, true, false, true, "3-9-7.a.3", 180)]
    [InlineData(WakeCategory.B, WakeCategory.F, 1000, false, true, true, false, true, "3-9-7.a.3", 180)]
    [InlineData(WakeCategory.B, WakeCategory.F, 1000, false, true, false, false, true, "3-9-6.f", 120)]
    [InlineData(WakeCategory.B, WakeCategory.F, 1000, false, false, false, false, false, "3-9-6.f", 120)]
    [InlineData(WakeCategory.B, WakeCategory.F, 1000, false, true, false, false, false, "3-9-7.a.3", 180)]
    [InlineData(WakeCategory.E, WakeCategory.I, 699, false, false, true, false, true, "3-9-6.g.1", 120)]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, false, false, true, true, true, "3-9-6.g.2", 120)]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, true, false, true, true, true, "3-9-7.a.2", 180)]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, false, true, true, true, true, "3-9-6.g.2", 120)]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, false, true, false, true, false, "3-9-6.g.2", 120)]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, true, true, false, true, false, "3-9-7.a.2", 180)]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, true, true, true, false, true, null, 0)]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, false, false, false, false, false, null, 0)]
    public void IntersectionInterval_FollowsTheRunwaysAndTheLeadsRoll(
        WakeCategory lead,
        WakeCategory follower,
        double feet,
        bool fromIntersection,
        bool thresholdsOffset,
        bool startsApart,
        bool cross,
        bool rolled,
        string? rule,
        double seconds
    )
    {
        LeaderRunway runway =
            feet > 0
                ? Leaders.Parallel(feet) with
                {
                    PathsCross = cross,
                    StartsApart = startsApart,
                    ThresholdsOffset = thresholdsOffset,
                }
                : Leaders.Same with
                {
                    StartsApart = startsApart,
                };
        LeaderWake wake = Leaders.Wake(Leader, lead) with
        {
            DepartureCategory = follower,
            FromIntersection = fromIntersection,
            Departed = Leaders.Rolled(runway, rolled ? Now : null, Now + 30),
        };
        bool intersection = rule?.StartsWith("3-9-7", StringComparison.Ordinal) == true;
        double opensAt = ((intersection || !rolled) ? Now + 30 : Now) + seconds;
        GateBlockKind kind = (intersection && rolled && (feet == 0)) ? GateBlockKind.IntersectionDeparture : GateBlockKind.Wake;

        Assert.Equal(rule is null ? null : new GateBlock(kind, Leader, rule, opensAt), DepartureWake.BlockBehind(wake, Now));
        if (!rolled)
        {
            LeaderWake unknown = wake with { Departed = Leaders.Rolled(runway, null, null) };
            Assert.Equal(rule is null ? null : new GateBlock(kind, Leader, rule, null), DepartureWake.BlockBehind(unknown, Now));
        }
    }

    /// <summary>A leader cleared and not rolling is judged by the takeoff to come, whatever it did before.</summary>
    [Theory]
    [InlineData(false, false, "3-9-6.f")]
    [InlineData(true, false, "3-9-6.f")]
    [InlineData(true, true, "3-9-7.a.3")]
    public void LeaderAwaitingItsRoll_ClosesWithNoOpeningTime(bool startsApart, bool thresholdsOffset, string rule)
    {
        LeaderWake wake = Leaders.Wake(Leader, WakeCategory.B) with
        {
            Awaited = Leaders.Parallel(1000) with { StartsApart = startsApart, ThresholdsOffset = thresholdsOffset },
            Departed = Leaders.Rolled(Leaders.Same, Now, Now + 30),
        };

        Assert.Equal(Wake(rule, null), DepartureWake.BlockBehind(wake, Now));
        Assert.Null(DepartureWake.BlockBehind(wake with { Category = WakeCategory.F }, Now));
    }

    [Theory]
    [InlineData(WakeCategory.E, WakeCategory.I, 699.9, false, "3-9-6.k")]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, false, null)]
    [InlineData(WakeCategory.E, WakeCategory.I, 700, true, "3-9-6.k")]
    [InlineData(WakeCategory.E, WakeCategory.I, 2499.9, false, null)]
    [InlineData(WakeCategory.E, WakeCategory.I, 2500, true, "3-9-6.k")]
    [InlineData(WakeCategory.E, WakeCategory.I, 2500, false, null)]
    [InlineData(WakeCategory.E, WakeCategory.H, 2500, true, null)]
    [InlineData(WakeCategory.B, WakeCategory.F, 2499.9, false, "3-9-6.j")]
    [InlineData(WakeCategory.B, WakeCategory.F, 2500, true, null)]
    [InlineData(WakeCategory.F, WakeCategory.I, 100, true, null)]
    public void LeaderGoneFromTheOtherEndOfAParallel_OwesByTheSpacing(WakeCategory lead, WakeCategory follower, double feet, bool cross, string? rule)
    {
        LeaderWake wake = Leaders.Wake(Leader, lead) with
        {
            DepartureCategory = follower,
            Departed = Leaders.FromOtherEnd(Leaders.Parallel(feet) with { PathsCross = cross }, Now),
        };

        Assert.Equal(rule is null ? [] : [Opposite(rule, Now + 180)], Judge(Leaders.Row(wake), InPosition));
    }

    /// <summary>On its own runway a category I waits behind a category F or G, and behind a category H from an intersection.</summary>
    [Theory]
    [InlineData(WakeCategory.F, WakeCategory.I, false, "3-9-6.m")]
    [InlineData(WakeCategory.G, WakeCategory.I, false, "3-9-6.m")]
    [InlineData(WakeCategory.H, WakeCategory.I, false, null)]
    [InlineData(WakeCategory.H, WakeCategory.I, true, "3-9-7.a.1")]
    [InlineData(WakeCategory.I, WakeCategory.I, true, null)]
    [InlineData(WakeCategory.F, WakeCategory.H, true, null)]
    [InlineData(WakeCategory.E, WakeCategory.I, true, "3-9-6.k")]
    [InlineData(WakeCategory.B, WakeCategory.F, true, "3-9-6.j")]
    public void OtherEndOfTheSameRunway_NamesTheParagraphThatApplies(WakeCategory lead, WakeCategory follower, bool fromIntersection, string? rule)
    {
        LeaderWake wake = Leaders.Wake(Leader, lead) with { DepartureCategory = follower, FromIntersection = fromIntersection };
        LeaderRow gone = Leaders.Row(wake with { Departed = Leaders.FromOtherEnd(Leaders.Same, Now) });
        LeaderRow untimed = Leaders.Row(wake with { Departed = Leaders.FromOtherEnd(Leaders.Same, null) });
        LeaderRow there = gone with { UsesFromOtherEnd = OtherEndUse.SameRunway };

        Assert.Equal(rule is null ? [] : [Opposite(rule, Now + 180)], Judge(gone, InPosition));
        Assert.Equal(rule is null ? [] : [Opposite(rule, null)], Judge(untimed, InPosition));
        Assert.Equal([Opposite(rule ?? "3-9-6.j", null)], Judge(there, InPosition));
    }

    /// <summary>On a close parallel the paragraphs for one runway do not apply.</summary>
    [Theory]
    [InlineData(WakeCategory.F, "3-9-6.j")]
    [InlineData(WakeCategory.E, "3-9-6.k")]
    public void UseOfACloseParallelFromTheOtherEnd_ClosesWithNoOpeningTime(WakeCategory lead, string rule)
    {
        LeaderWake wake = Leaders.Wake(Leader, lead) with { DepartureCategory = WakeCategory.I };

        Assert.Equal([Opposite(rule, null)], Judge(Leaders.Row(wake) with { UsesFromOtherEnd = OtherEndUse.CloseParallel }, InPosition));
    }

    /// <summary>The use still blocks outright where 3-9-6.k does not apply, by the general paragraph.</summary>
    [Theory]
    [InlineData(700, false, "3-9-6.j")]
    [InlineData(700, true, "3-9-6.k")]
    [InlineData(699.9, false, "3-9-6.k")]
    public void UseOfACloseParallelByACategoryE_NamesKOnlyWhereItApplies(double feet, bool cross, string rule)
    {
        LeaderRunway runway = Leaders.Parallel(feet) with { PathsCross = cross };
        LeaderWake wake = Leaders.Wake(Leader, WakeCategory.E) with { DepartureCategory = WakeCategory.I };
        LeaderRow cleared = Leaders.Row(wake with { AwaitedFromOtherEnd = runway }) with { UsesFromOtherEnd = OtherEndUse.CloseParallel };
        LeaderRow gone = Leaders.Row(wake with { Departed = Leaders.FromOtherEnd(runway, Now) }) with
        {
            UsesFromOtherEnd = OtherEndUse.CloseParallel,
        };

        Assert.Equal([Opposite(rule, null)], Judge(cleared, InPosition));
        Assert.Equal([Opposite(rule, null)], Judge(gone, InPosition));
    }

    /// <summary>Cleared there and not rolling, a category E owes a category I its wake only where 3-9-6.k applies.</summary>
    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "3-9-6.k")]
    public void CategoryEAwaitingItsRollAtTheOtherEndOfAParallel700FtAway_OwesOnlyWithCrossingPaths(bool cross, string? rule)
    {
        LeaderWake wake = Leaders.Wake(Leader, WakeCategory.E) with
        {
            DepartureCategory = WakeCategory.I,
            AwaitedFromOtherEnd = Leaders.Parallel(700) with { PathsCross = cross },
        };

        Assert.Equal(rule is null ? null : Opposite(rule, null), OppositeDirection.WakeBlockBy(wake, JudgedOperation.Takeoff, Now));
        Assert.Equal(rule is null ? null : Opposite(rule, null), WakeOwed.Behind([wake], Now));
    }

    /// <summary>One cleared from the other end closes the gate by its use of the runway; the wake it will leave is a question of its own.</summary>
    [Fact]
    public void LeaderAwaitingItsRollAtTheOtherEnd_OwesItsWakeOnly()
    {
        LeaderWake heavy = Leaders.Wake(Leader, WakeCategory.B) with { AwaitedFromOtherEnd = Leaders.Parallel(1000) };
        LeaderWake light = heavy with { Category = WakeCategory.F };
        LeaderWake lightNow = light with { Departed = Leaders.FromOtherEnd(Leaders.Parallel(1000), Now) };

        Assert.Equal(Opposite("3-9-6.j", null), OppositeDirection.WakeBlockBy(heavy, JudgedOperation.Takeoff, Now));
        Assert.Null(OppositeDirection.WakeBlockBy(light, JudgedOperation.Takeoff, Now));
        Assert.Null(OppositeDirection.WakeBlockBy(lightNow, JudgedOperation.Takeoff, Now));
        Assert.Empty(Judge(Leaders.Row(heavy), InPosition));
    }

    [Fact]
    public void WakeOwedBehindSeveral_IsTheOneThatEndsLast_TheFirstOfTwoThatEndTogether()
    {
        LeaderWake early = Leaders.Wake("EARLY", WakeCategory.B) with { Departed = Leaders.Rolled(Leaders.Same, Now, null) };
        LeaderWake late = early with { AircraftId = "LATE", Departed = Leaders.Rolled(Leaders.Same, Now + 10, null) };
        LeaderWake twin = late with { AircraftId = "TWIN" };
        LeaderWake untimed = early with { AircraftId = "UNTIMED", Departed = Leaders.FromOtherEnd(Leaders.Same, null) };
        LeaderWake light = early with { AircraftId = "LIGHT", Category = WakeCategory.F };

        Assert.Null(WakeOwed.Behind([], Now));
        Assert.Null(WakeOwed.Behind([light], Now));
        Assert.Equal("LATE", WakeOwed.Behind([early, light, late, twin], Now)?.AircraftId);
        Assert.Equal("TWIN", WakeOwed.Behind([twin, late, early], Now)?.AircraftId);
        Assert.Equal("UNTIMED", WakeOwed.Behind([late, untimed, twin], Now)?.AircraftId);
        Assert.Equal("UNTIMED", WakeOwed.Behind([untimed, late], Now)?.AircraftId);
    }

    /// <summary>
    /// One aircraft closes the gate by one use of the runway: from the other end, else as it lines up or has landed, else as a departure
    /// ahead.
    /// </summary>
    [Theory]
    [InlineData(SurfaceUseKind.LiningUp, GateBlockKind.LineUpOperation)]
    [InlineData(SurfaceUseKind.LanderOnPavement, GateBlockKind.RunwayOccupied)]
    [InlineData(SurfaceUseKind.LanderOffPavement, GateBlockKind.RunwayFouled)]
    [InlineData(SurfaceUseKind.OnSurface, GateBlockKind.PrecedingDeparture)]
    [InlineData(SurfaceUseKind.Fouling, GateBlockKind.PrecedingDeparture)]
    [InlineData(SurfaceUseKind.Crossing, GateBlockKind.PrecedingDeparture)]
    public void AircraftWithSeveralUses_IsListedForTheFirstThatApplies(SurfaceUseKind kind, GateBlockKind whenAhead)
    {
        var use = new SurfaceUse(Leader, kind, TurningOff: false, ClearSeconds: null);
        LeaderRow ahead = Leaders.Row(Leaders.Wake(Leader, WakeCategory.F)) with { Ahead = new LeaderSpacing(null) };

        Assert.Equal(whenAhead, Assert.Single(Judge(ahead, InPosition, use)).Kind);
        Assert.Equal([Opposite("3-9-6.j", null)], Judge(ahead with { UsesFromOtherEnd = OtherEndUse.SameRunway }, InPosition, use));
    }

    /// <summary>A departure ahead that has its distance, or a lander about to be clear, hides the aircraft's lesser uses too.</summary>
    [Fact]
    public void UseThatMakesNoBlock_StillHidesTheOnesAfterIt()
    {
        LeaderRow gone = Leaders.Row(Leaders.Wake(Leader, WakeCategory.F)) with { Ahead = new LeaderSpacing(-5) };
        DepartureRow atHoldShort = InPosition with { InPosition = false };

        Assert.Empty(Judge(gone, InPosition, new SurfaceUse(Leader, SurfaceUseKind.OnSurface, TurningOff: false, ClearSeconds: null)));
        Assert.Empty(
            Judge(
                gone with
                {
                    Ahead = new LeaderSpacing(null),
                },
                atHoldShort,
                new SurfaceUse(Leader, SurfaceUseKind.LanderOnPavement, TurningOff: true, ClearSeconds: 0)
            )
        );
    }

    private static GateBlock Wake(string rule, double? opensAt) => new(GateBlockKind.Wake, Leader, rule, opensAt);

    private static GateBlock Opposite(string rule, double? opensAt) => new(GateBlockKind.OppositeDirection, Leader, rule, opensAt);

    private static IReadOnlyList<GateBlock> Judge(LeaderRow row, DepartureRow departure, params SurfaceUse[] surface) =>
        TakeoffGate
            .Judge(
                new TakeoffQuestion
                {
                    NowSeconds = Now,
                    LagSeconds = 5,
                    Departure = departure,
                    Runway = new TakeoffRunway
                    {
                        End = "28R",
                        ArrivalCutoffNm = null,
                        Arrivals = [],
                        Surface = surface,
                    },
                    Leaders = [row],
                }
            )
            .Blocks;
}
