using Xunit;

namespace Yaat.Sim.Tests;

/// <summary>
/// <see cref="NavigationTarget.IsPatternPointName"/> recognizes the synthetic navigation targets the pattern entry and
/// teardrop re-entry phases fly to, which no aircraft can be sent direct to, and nothing else.
/// </summary>
public class NavigationTargetPatternPointNameTests
{
    [Theory]
    [InlineData("PTN-LEADIN", true)]
    [InlineData("PTN-ENTRY", true)]
    [InlineData("TDROP-OUT", true)]
    [InlineData("TDROP-LI", true)]
    [InlineData("TDROP-ABM", true)]
    [InlineData("ARC01", false)]
    [InlineData("BDEGA", false)]
    [InlineData("ptn-leadin", false)]
    [InlineData("", false)]
    public void IsPatternPointName_RecognizesExactlyTheFivePatternTargets(string name, bool expected) =>
        Assert.Equal(expected, NavigationTarget.IsPatternPointName(name));
}
