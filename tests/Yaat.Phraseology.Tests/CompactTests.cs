using Xunit;

namespace Yaat.Phraseology.Tests;

/// <summary>The written forms, at their edges.</summary>
public class CompactTests
{
    [Theory]
    [InlineData("08r", "8R")]
    [InlineData("28L", "28L")]
    [InlineData("1", "1")]
    [InlineData("", "")]
    public void Runway_DropsThePaddingZero(string input, string expected) => Assert.Equal(expected, Compact.Runway(input));

    [Theory]
    [InlineData(90, "090")]
    [InlineData(0, "000")]
    [InlineData(360, "000")]
    [InlineData(-90, "270")]
    public void Heading_KeepsThreeDigits(int input, string expected) => Assert.Equal(expected, Compact.Heading(input));

    [Theory]
    [InlineData(0, "")]
    [InlineData(4500, "4500")]
    [InlineData(17999, "17999")]
    [InlineData(18000, "FL180")]
    [InlineData(18050, "18050")]
    public void Altitude_WritesFeetOrAFlightLevel(int input, string expected) => Assert.Equal(expected, Compact.Altitude(input));

    [Theory]
    [InlineData(5000, "5,000")]
    [InlineData(18000, "FL180")]
    [InlineData(18050, "FL180")]
    [InlineData(0, "0")]
    public void GroupedAltitude_GroupsFeetOrAFlightLevel(int input, string expected) => Assert.Equal(expected, Compact.GroupedAltitude(input));
}
