using Xunit;

namespace Yaat.Phraseology.Tests;

/// <summary>Numbers as they are said, at their edges.</summary>
public class NumberWordsTests
{
    [Theory]
    [InlineData(0, 0, "zero")]
    [InlineData(250, 0, "two five zero")]
    [InlineData(7, 3, "zero zero seven")]
    [InlineData(-5, 0, "-5")]
    public void Digits_SpellsEachDigit(int value, int minWidth, string expected) => Assert.Equal(expected, NumberWords.Digits(value, minWidth));

    [Theory]
    [InlineData(0, "zero")]
    [InlineData(5, "five")]
    [InlineData(13, "thirteen")]
    [InlineData(21, "twenty one")]
    [InlineData(99, "ninety nine")]
    [InlineData(100, "one zero zero")]
    public void Cardinal_SaysSmallNumbersAsWords(int input, string expected) => Assert.Equal(expected, NumberWords.Cardinal(input));

    [Fact]
    public void Cardinal_RejectsANegativeNumber() => Assert.Throws<ArgumentOutOfRangeException>(() => NumberWords.Cardinal(-1));

    [Theory]
    [InlineData(5, "five")]
    [InlineData(45, "forty five")]
    [InlineData(100, "one hundred")]
    [InlineData(105, "one zero five")]
    [InlineData(270, "two seventy")]
    [InlineData(0, "zero")]
    [InlineData(361, "three six one")]
    public void Degrees_SaysATurn(int input, string expected) => Assert.Equal(expected, NumberWords.Degrees(input));

    [Theory]
    [InlineData(0, "zero zero zero")]
    [InlineData(90, "zero nine zero")]
    [InlineData(360, "zero zero zero")]
    [InlineData(-90, "two seven zero")]
    public void HeadingDigits_SaysThreeDigits(int input, string expected) => Assert.Equal(expected, NumberWords.HeadingDigits(input));

    [Theory]
    [InlineData(0, "")]
    [InlineData(50, "")]
    [InlineData(4500, "four thousand five hundred")]
    [InlineData(10500, "one zero thousand five hundred")]
    [InlineData(17999, "one seven thousand nine hundred")]
    [InlineData(18000, "flight level one eight zero")]
    [InlineData(18050, "one eight thousand")]
    public void Altitude_SaysThousandsOrAFlightLevel(int input, string expected) => Assert.Equal(expected, NumberWords.Altitude(input));

    [Theory]
    [InlineData(9900, "nine thousand nine hundred")]
    [InlineData(10500, "ten thousand five hundred")]
    [InlineData(11000, "eleven thousand")]
    [InlineData(18000, "flight level one eight zero")]
    public void AltitudeGroup_GroupsFromTenToEighteenThousand(int input, string expected) => Assert.Equal(expected, NumberWords.AltitudeGroup(input));

    [Theory]
    [InlineData(4500, false)]
    [InlineData(17900, false)]
    [InlineData(18000, true)]
    [InlineData(18050, false)]
    public void IsFlightLevel_StartsAtEighteenThousand(int input, bool expected) => Assert.Equal(expected, NumberWords.IsFlightLevel(input));

    [Theory]
    [InlineData(250, "two five zero")]
    public void Speed_SaysDigits(int input, string expected) => Assert.Equal(expected, NumberWords.Speed(input));

    [Theory]
    [InlineData(90, "nine zero")]
    [InlineData(200, "two hundred")]
    [InlineData(250, "two fifty")]
    [InlineData(255, "two five five")]
    public void SpeedGroup_GroupsRoundTens(int input, string expected) => Assert.Equal(expected, NumberWords.SpeedGroup(input));

    [Theory]
    [InlineData(3, "three")]
    [InlineData(10, "one zero")]
    [InlineData(2.5, "two point five")]
    [InlineData(0.25, "point two five")]
    public void Miles_SaysWholeAndDecimalMiles(double input, string expected) => Assert.Equal(expected, NumberWords.Miles(input));

    [Theory]
    [InlineData(0.78, "point seven eight")]
    [InlineData(1.5, "one point five zero")]
    public void Mach_SaysTwoDecimals(double input, string expected) => Assert.Equal(expected, NumberWords.Mach(input));

    [Theory]
    [InlineData(4500, "four five zero zero")]
    [InlineData(-1, "")]
    public void FlightNumberDigits_SaysEachDigit(int input, string expected) => Assert.Equal(expected, NumberWords.FlightNumberDigits(input));

    [Theory]
    [InlineData(5, "five")]
    [InlineData(12, "twelve")]
    [InlineData(123, "one twenty three")]
    [InlineData(1234, "twelve thirty four")]
    [InlineData(1005, "ten zero five")]
    [InlineData(-1, "")]
    public void FlightNumberPaired_PairsFromTheRight(int input, string expected) => Assert.Equal(expected, NumberWords.FlightNumberPaired(input));

    [Theory]
    [InlineData(127.2, "one two seven point two")]
    [InlineData(121.5, "one two one point five")]
    [InlineData(125.35, "one two five point three five")]
    [InlineData(369, "three six nine point zero")]
    public void Frequency_SaysDigitsAndPoint(double input, string expected) => Assert.Equal(expected, NumberWords.Frequency(input));

    [Theory]
    [InlineData(125.35, true, "twenty five thirty five")]
    [InlineData(121.5, true, "twenty one point five")]
    [InlineData(127.05, true, "one two seven point zero five")]
    [InlineData(125.35, false, "one two five point three five")]
    public void Frequency_GroupsOnlyWhereItCan(double mhz, bool grouped, string expected) =>
        Assert.Equal(expected, NumberWords.Frequency(mhz, grouped));
}
