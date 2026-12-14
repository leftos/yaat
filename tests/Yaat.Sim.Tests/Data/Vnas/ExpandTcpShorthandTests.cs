using Xunit;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests.Data.Vnas;

/// <summary>
/// <see cref="ArtccConfigResolver.ExpandTcpShorthand"/> on the real ZOA snapshot, from a FAT position (subset 1):
/// a full code is a TCP only when it is TCP-shaped (one subset digit plus one sector letter), so runway text such
/// as "29L" is not a handoff target (YAAT-3796).
/// </summary>
public class ExpandTcpShorthandTests
{
    [Theory]
    [InlineData("29L", null)] // runway text: not TCP-shaped
    [InlineData("12A", null)] // two digits + letter: not TCP-shaped
    [InlineData("1F", "1F")] // full TCP code
    [InlineData("H", "1H")] // letter only: the sender's subset
    public void FromFatSubsetOne_ExpandsOnlyTcpShapedEntries(string input, string? expected)
    {
        ArtccConfigRoot? config = TestArtccConfig.LoadZoa();
        Assert.NotNull(config);

        Assert.Equal(expected, config.ExpandTcpShorthand("FAT", input, 1));
    }
}
