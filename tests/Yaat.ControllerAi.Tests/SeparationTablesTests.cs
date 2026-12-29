using Xunit;
using Yaat.ControllerAi.Picture;
using Yaat.ControllerAi.Runways;

namespace Yaat.ControllerAi.Tests;

/// <summary>Every category pair of the wake turbulence and same-runway tables of 7110.65 3-9-6 and 3-10-3, the values written out.</summary>
public class SeparationTablesTests
{
    private const double Far = 1_000_000;

    /// <summary>Seconds behind a departure on the same runway: a row per lead A to I, a column per follower A to I; 0 for none.</summary>
    private static readonly int[][] WakeSeconds =
    [
        [0, 180, 180, 180, 180, 180, 180, 180, 180],
        [0, 120, 120, 120, 120, 120, 120, 120, 120],
        [0, 0, 0, 0, 120, 120, 120, 120, 120],
        [0, 120, 120, 120, 120, 120, 120, 120, 120],
        [0, 0, 0, 0, 0, 0, 0, 0, 120],
        [0, 0, 0, 0, 0, 0, 0, 0, 0],
        [0, 0, 0, 0, 0, 0, 0, 0, 0],
        [0, 0, 0, 0, 0, 0, 0, 0, 0],
        [0, 0, 0, 0, 0, 0, 0, 0, 0],
    ];

    [Fact]
    public void WakeInterval_FollowsParagraph396ForEveryPair()
    {
        for (WakeCategory lead = WakeCategory.A; lead <= WakeCategory.I; lead++)
        {
            for (WakeCategory follower = WakeCategory.A; follower <= WakeCategory.I; follower++)
            {
                int seconds = WakeSeconds[(int)lead][(int)follower];
                bool behindE = lead == WakeCategory.E;
                WakeInterval? expected = seconds == 0 ? null : new WakeInterval(seconds, behindE ? "7110.65 §3-9-6(g)" : "7110.65 §3-9-6(f)");

                Assert.Equal(expected, WakeIntervals.BehindDeparture(lead, follower, asOneRunway: true));
                Assert.Equal(behindE ? null : expected, WakeIntervals.BehindDeparture(lead, follower, asOneRunway: false));
            }
        }
    }

    /// <summary>A foot short of the distance is not enough unless the one ahead is over the runway end; on the ground nothing is.</summary>
    [Theory]
    [InlineData(RunwayCategory.I, RunwayCategory.I, 3000)]
    [InlineData(RunwayCategory.I, RunwayCategory.II, 4500)]
    [InlineData(RunwayCategory.I, RunwayCategory.III, 6000)]
    [InlineData(RunwayCategory.II, RunwayCategory.I, 3000)]
    [InlineData(RunwayCategory.II, RunwayCategory.II, 4500)]
    [InlineData(RunwayCategory.II, RunwayCategory.III, 6000)]
    [InlineData(RunwayCategory.III, RunwayCategory.I, 6000)]
    [InlineData(RunwayCategory.III, RunwayCategory.II, 6000)]
    [InlineData(RunwayCategory.III, RunwayCategory.III, 6000)]
    public void SameRunwayDistance_BindsOnBothSidesOfItsLimit(RunwayCategory preceding, RunwayCategory succeeding, double feet)
    {
        Assert.Equal(feet, SameRunwayMinima.DepartureBehindDepartureFt(preceding, succeeding));
        Assert.Equal(feet, SameRunwayMinima.ArrivalBehindDepartureFt(preceding, succeeding));
        foreach (Func<bool, bool, double, RunwayCategory, RunwayCategory, bool> satisfied in BehindDeparture())
        {
            Assert.True(satisfied(false, true, feet, preceding, succeeding));
            Assert.False(satisfied(false, true, feet - 1, preceding, succeeding));
            Assert.False(satisfied(false, false, Far, preceding, succeeding));
            Assert.True(satisfied(true, true, 0, preceding, succeeding));
        }
    }

    /// <summary>Behind a landed aircraft the distance is an exception, and there is none with a category III on either side (3-10-3.a.1).</summary>
    [Theory]
    [InlineData(RunwayCategory.I, RunwayCategory.I, 3000.0)]
    [InlineData(RunwayCategory.I, RunwayCategory.II, 4500.0)]
    [InlineData(RunwayCategory.I, RunwayCategory.III, null)]
    [InlineData(RunwayCategory.II, RunwayCategory.I, 3000.0)]
    [InlineData(RunwayCategory.II, RunwayCategory.II, 4500.0)]
    [InlineData(RunwayCategory.II, RunwayCategory.III, null)]
    [InlineData(RunwayCategory.III, RunwayCategory.I, null)]
    [InlineData(RunwayCategory.III, RunwayCategory.II, null)]
    [InlineData(RunwayCategory.III, RunwayCategory.III, null)]
    public void LandingBehindLanding_HasItsExceptionOnlyWithoutACategoryIii(RunwayCategory preceding, RunwayCategory succeeding, double? feet)
    {
        Assert.Equal(feet, SameRunwayMinima.LandingBehindLandingExceptionFt(preceding, succeeding));
        Assert.True(SameRunwayMinima.ArrivalBehindLandingSatisfied(true, true, 0, preceding, succeeding));
        Assert.Equal(feet is not null, SameRunwayMinima.ArrivalBehindLandingSatisfied(false, true, feet ?? Far, preceding, succeeding));
        Assert.False(SameRunwayMinima.ArrivalBehindLandingSatisfied(false, true, (feet ?? Far) - 1, preceding, succeeding));
        Assert.False(SameRunwayMinima.ArrivalBehindLandingSatisfied(false, false, Far, preceding, succeeding));
    }

    private static Func<bool, bool, double, RunwayCategory, RunwayCategory, bool>[] BehindDeparture() =>
        [SameRunwayMinima.DepartureBehindDepartureSatisfied, SameRunwayMinima.ArrivalBehindDepartureSatisfied];
}
