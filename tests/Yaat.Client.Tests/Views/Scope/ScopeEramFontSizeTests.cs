using Xunit;
using Yaat.Client.Views.Scope;

namespace Yaat.Client.Tests.Views.Scope;

/// <summary>
/// CRC's ERAM FONT sizes (<see cref="EramFontSizes"/>): FDB 1-5, LDB 1-5 and RDB 1-3, each 1 by default; a size steps from the
/// Scope's ERAM text base, realistic text one ladder index a step and compact text 2 pt a step, clamped to the ladder and to
/// CHAR's range, so the default sizes draw today's text.
/// </summary>
public class ScopeEramFontSizeTests
{
    [Fact]
    public void TheDefaults_AreOneEach()
    {
        Assert.Equal(new EramFontSizes(1, 1, 1), EramFontSizes.Default);
        Assert.Equal(1, EramFontSizes.Min);
    }

    [Theory]
    [InlineData(EramFontKind.Fdb, 5)]
    [InlineData(EramFontKind.Ldb, 5)]
    [InlineData(EramFontKind.Rdb, 3)]
    public void EachKind_HasCrcsTop(EramFontKind kind, int max) => Assert.Equal(max, EramFontSizes.MaxOf(kind));

    [Fact]
    public void With_SetsOnlyTheKindAsked_AndTheIndexerReadsEachKind()
    {
        EramFontSizes sizes = EramFontSizes.Default.With(EramFontKind.Ldb, 3).With(EramFontKind.Rdb, 2);

        Assert.Equal(new EramFontSizes(1, 3, 2), sizes);
        Assert.Equal(1, sizes[EramFontKind.Fdb]);
        Assert.Equal(3, sizes[EramFontKind.Ldb]);
        Assert.Equal(2, sizes[EramFontKind.Rdb]);
    }

    // Realistic: ladder index = clamp(base + (n - 1), 0, 4), the base being the ERAM text size preference.
    [Theory]
    [InlineData(1, 1, 1)]
    [InlineData(0, 1, 0)]
    [InlineData(4, 1, 4)]
    [InlineData(0, 3, 2)]
    [InlineData(1, 2, 2)]
    [InlineData(1, 4, 4)]
    [InlineData(1, 5, 4)]
    [InlineData(0, 5, 4)]
    [InlineData(2, 3, 4)]
    [InlineData(3, 2, 4)]
    [InlineData(4, 5, 4)]
    public void RealisticSize_StepsOneLadderIndexASize_AndClampsAtTheTop(int baseSize, int n, int expected) =>
        Assert.Equal(expected, EramFontSizes.RealisticSize(baseSize, n));

    [Fact]
    public void RealisticDefault_DrawsTodaysStrike() =>
        Assert.Equal(14, ScopeTextFonts.EramStrikePx[EramFontSizes.RealisticSize(1, EramFontSizes.DefaultSize)]);

    // Compact: points = clamp(CHAR + 2 * (n - 1), 8, 24).
    [Theory]
    [InlineData(12f, 1, 12f)]
    [InlineData(8f, 1, 8f)]
    [InlineData(24f, 1, 24f)]
    [InlineData(12f, 2, 14f)]
    [InlineData(12f, 5, 20f)]
    [InlineData(10f, 4, 16f)]
    [InlineData(20f, 3, 24f)]
    [InlineData(23f, 2, 24f)]
    [InlineData(24f, 5, 24f)]
    public void CompactPoints_StepTwoPointsASize_AndClampAtCharsTop(float charSize, int n, float expected) =>
        Assert.Equal(expected, EramFontSizes.CompactPoints(charSize, n));

    [Theory]
    [InlineData(ScopeBlockLevel.Full, EramFontKind.Fdb)]
    [InlineData(ScopeBlockLevel.Dwell, EramFontKind.Fdb)]
    [InlineData(ScopeBlockLevel.Limited, EramFontKind.Ldb)]
    [InlineData(ScopeBlockLevel.Partial, EramFontKind.Ldb)]
    [InlineData(ScopeBlockLevel.Ground, EramFontKind.Ldb)]
    public void KindOf_TakesFdbForFullContent_AndLdbForEveryOtherBlock(ScopeBlockLevel level, EramFontKind kind) =>
        Assert.Equal(kind, EramFontSizes.KindOf(level));
}
