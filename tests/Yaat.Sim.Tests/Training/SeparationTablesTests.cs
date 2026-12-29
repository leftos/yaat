using Xunit;
using Yaat.Sim.Simulation;
using Yaat.Sim.Training;

namespace Yaat.Sim.Tests.Training;

/// <summary>Every category pair of the wake turbulence and same-runway tables of 7110.65 3-9-6 and 3-10-3, the values written out.</summary>
public class SeparationTablesTests
{
    private const double End = double.PositiveInfinity;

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
    public void DepartureWakeInterval_FollowsParagraph396ForEveryPair()
    {
        for (CwtCategory lead = CwtCategory.A; lead <= CwtCategory.I; lead++)
        {
            for (CwtCategory follower = CwtCategory.A; follower <= CwtCategory.I; follower++)
            {
                int seconds = WakeSeconds[lead - CwtCategory.A][follower - CwtCategory.A];
                bool behindE = lead == CwtCategory.E;
                DepartureWakeInterval? expected =
                    seconds == 0 ? null : new DepartureWakeInterval(seconds, behindE ? "7110.65 §3-9-6(g)" : "7110.65 §3-9-6(f)");

                Assert.Equal(expected, RunwayDepartureSeparation.DepartureWakeIntervalFor(lead, follower, sameRunwayOrParallelUnder700Ft: true));
                Assert.Equal(
                    behindE ? null : expected,
                    RunwayDepartureSeparation.DepartureWakeIntervalFor(lead, follower, sameRunwayOrParallelUnder700Ft: false)
                );
            }
        }
    }

    /// <summary>A foot short of the distance is not enough unless the one ahead is over the runway end; on the ground nothing is.</summary>
    [Theory]
    [InlineData(SrsCategory.I, SrsCategory.I, 3000)]
    [InlineData(SrsCategory.I, SrsCategory.II, 4500)]
    [InlineData(SrsCategory.I, SrsCategory.III, 6000)]
    [InlineData(SrsCategory.II, SrsCategory.I, 3000)]
    [InlineData(SrsCategory.II, SrsCategory.II, 4500)]
    [InlineData(SrsCategory.II, SrsCategory.III, 6000)]
    [InlineData(SrsCategory.III, SrsCategory.I, 6000)]
    [InlineData(SrsCategory.III, SrsCategory.II, 6000)]
    [InlineData(SrsCategory.III, SrsCategory.III, 6000)]
    public void SameRunwayDistance_BindsOnBothSidesOfItsLimit(SrsCategory preceding, SrsCategory succeeding, double feet)
    {
        Assert.Equal(feet, SameRunwaySeparation.RequiredDepartureBehindDepartureFt(preceding, succeeding));
        Assert.Equal(feet, SameRunwaySeparation.RequiredArrivalBehindDepartureFt(preceding, succeeding));
        foreach (Func<bool, bool, double, SrsCategory, SrsCategory, bool> satisfied in BehindDeparture())
        {
            Assert.True(satisfied(false, true, feet, preceding, succeeding));
            Assert.False(satisfied(false, true, feet - 1, preceding, succeeding));
            Assert.False(satisfied(false, false, End, preceding, succeeding));
            Assert.True(satisfied(true, true, 0, preceding, succeeding));
        }
    }

    /// <summary>Behind a landed aircraft the distance is an exception, and there is none with a category III on either side (3-10-3.a.1).</summary>
    [Theory]
    [InlineData(SrsCategory.I, SrsCategory.I, 3000.0)]
    [InlineData(SrsCategory.I, SrsCategory.II, 4500.0)]
    [InlineData(SrsCategory.I, SrsCategory.III, null)]
    [InlineData(SrsCategory.II, SrsCategory.I, 3000.0)]
    [InlineData(SrsCategory.II, SrsCategory.II, 4500.0)]
    [InlineData(SrsCategory.II, SrsCategory.III, null)]
    [InlineData(SrsCategory.III, SrsCategory.I, null)]
    [InlineData(SrsCategory.III, SrsCategory.II, null)]
    [InlineData(SrsCategory.III, SrsCategory.III, null)]
    public void LandingBehindLanding_HasItsExceptionOnlyWithoutACategoryIii(SrsCategory preceding, SrsCategory succeeding, double? feet)
    {
        Assert.Equal(feet, SameRunwaySeparation.RequiredLandingBehindLandingExceptionFt(preceding, succeeding));
        Assert.True(SameRunwaySeparation.ArrivalBehindLandingSatisfied(true, true, 0, preceding, succeeding));
        Assert.Equal(feet is not null, SameRunwaySeparation.ArrivalBehindLandingSatisfied(false, true, feet ?? End, preceding, succeeding));
        Assert.False(SameRunwaySeparation.ArrivalBehindLandingSatisfied(false, true, (feet ?? End) - 1, preceding, succeeding));
        Assert.False(SameRunwaySeparation.ArrivalBehindLandingSatisfied(false, false, End, preceding, succeeding));
    }

    private static Func<bool, bool, double, SrsCategory, SrsCategory, bool>[] BehindDeparture() =>
        [SameRunwaySeparation.DepartureBehindDepartureSatisfied, SameRunwaySeparation.ArrivalBehindDepartureSatisfied];
}
