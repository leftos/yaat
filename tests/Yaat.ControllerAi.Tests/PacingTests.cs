using Xunit;
using Yaat.ControllerAi.Desks;

namespace Yaat.ControllerAi.Tests;

/// <summary>The gaps between transmissions, drawn from the seed, the position and the count, and the think time.</summary>
public class PacingTests
{
    private const string Ground = "OAK_GND";
    private const int Draws = 1000;

    [Fact]
    public void Gap_StaysWithinThreeAndSevenSeconds()
    {
        foreach (ulong seed in new ulong[] { 0, 1, 2, ulong.MaxValue })
        {
            Assert.All(GapsByCount(seed), gap => Assert.InRange(gap, 3, 7));
        }
    }

    [Fact]
    public void Gaps_OfNeighbouringCounts_AreSpreadAndUnrelated() => AssertSpreadAndUnrelated(GapsByCount(1));

    [Fact]
    public void Gaps_OfNeighbouringSeeds_AreSpreadAndUnrelated() =>
        AssertSpreadAndUnrelated([.. Enumerable.Range(0, Draws).Select(seed => Pacing.GapSeconds((ulong)seed, Ground, 0))]);

    [Fact]
    public void SameSeedAndPosition_GiveTheSameGaps_AndAnotherSeedOrPositionGivesOthers()
    {
        double[] gaps = Transmit(new Pacing(11, Ground));

        Assert.Equal(gaps, Transmit(new Pacing(11, Ground)));
        Assert.NotEqual(gaps, Transmit(new Pacing(12, Ground)));
        Assert.NotEqual(gaps, Transmit(new Pacing(11, "OAK_TWR")));
    }

    [Fact]
    public void Position_SpeaksOncePerTick_ThenWaitsForTheGap()
    {
        var pacing = new Pacing(1, Ground);
        Assert.True(pacing.CanTransmit(-50));

        pacing.MarkTransmitted(100);
        Assert.False(pacing.CanTransmit(200));

        pacing.BeginTick();
        double free = 100 + Pacing.GapSeconds(1, Ground, 0);
        Assert.False(pacing.CanTransmit(free - 0.001));
        Assert.True(pacing.CanTransmit(free));
    }

    [Fact]
    public void Reset_FreesTheFrequency_AndDrawsTheSameGapsAgain()
    {
        var pacing = new Pacing(1, Ground);
        double[] before = Transmit(pacing);

        pacing.Reset();

        Assert.True(pacing.CanTransmit(0));
        Assert.Equal(before, Transmit(pacing));
    }

    [Fact]
    public void ThinkTime_IsTwoToEightSeconds_AndDiffersByAircraftAndRule()
    {
        double[] draws = [.. Enumerable.Range(0, Draws).Select(i => Pacing.ThinkSeconds($"UAL{i}", "probe"))];

        Assert.All(draws, think => Assert.InRange(think, 2, 8));
        Assert.True(draws.Distinct().Count() > (Draws / 2));
        Assert.NotEqual(Pacing.ThinkSeconds("UAL1", "probe"), Pacing.ThinkSeconds("UAL1", "another"));
    }

    private static double[] GapsByCount(ulong seed) => [.. Enumerable.Range(0, Draws).Select(count => Pacing.GapSeconds(seed, Ground, count))];

    /// <summary>
    /// Each quarter of the range holds about a quarter of the gaps, and so does each quarter among the gaps that follow one of
    /// any quarter: with 250 and 62.5 expected, the bounds are five standard deviations wide.
    /// </summary>
    private static void AssertSpreadAndUnrelated(IReadOnlyList<double> gaps)
    {
        int[] quarters = [.. gaps.Select(gap => Math.Min(3, (int)(gap - 3)))];
        int[] counts = new int[4];
        int[,] pairs = new int[4, 4];
        for (int i = 0; i < quarters.Length; i++)
        {
            counts[quarters[i]]++;
            if (i > 0)
            {
                pairs[quarters[i - 1], quarters[i]]++;
            }
        }

        Assert.All(counts, count => Assert.InRange(count, 181, 319));
        Assert.All(pairs.Cast<int>(), count => Assert.InRange(count, 24, 101));
    }

    private static double[] Transmit(Pacing pacing)
    {
        double now = 0;
        var gaps = new List<double>();
        for (int i = 0; i < 20; i++)
        {
            pacing.BeginTick();
            pacing.MarkTransmitted(now);
            double next = pacing.NextTransmitAtSeconds ?? throw new InvalidOperationException("no gap was drawn");
            gaps.Add(next - now);
            now = next;
        }

        return [.. gaps];
    }
}
