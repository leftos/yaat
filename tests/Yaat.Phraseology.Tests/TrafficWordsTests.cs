using Xunit;

namespace Yaat.Phraseology.Tests;

/// <summary>Other traffic, airliner models, directions and the last touch before a voice.</summary>
public class TrafficWordsTests
{
    [Theory]
    [InlineData(WakeWord.None, "Hawaiian", "hawaiian")]
    [InlineData(WakeWord.Heavy, "Hawaiian heavy", "hawaiian heavy")]
    [InlineData(WakeWord.Super, "Hawaiian super", "hawaiian super")]
    public void Traffic_IsNamedWithItsWakeWord(WakeWord wake, string written, string spoken) =>
        Assert.Equal(new Said(written, spoken), TrafficWords.Of(new Traffic(new Name("Hawaiian", "hawaiian"), wake)));

    [Fact]
    public void Traffic_WithoutAName_HasNoWakeWord() =>
        Assert.Equal(new Said("traffic", "traffic"), TrafficWords.Of(new Traffic(null, WakeWord.Heavy)));

    [Theory]
    [InlineData("B738", "737", "seven thirty-seven")]
    [InlineData("b77w", "777", "triple seven")]
    [InlineData("A20N", "A320", "three twenty")]
    [InlineData("MD11", "MD-11", "m d eleven")]
    [InlineData("DH8D", "Dash 8", "dash eight")]
    public void AirlinerModel_IsWhatAControllerCallsIt(string designator, string written, string spoken) =>
        Assert.Equal(new Name(written, spoken), AirlinerModels.Of(designator));

    [Theory]
    [InlineData("C172")]
    [InlineData("")]
    public void AirlinerModel_OfAnyOtherType_IsUnknown(string designator) => Assert.Null(AirlinerModels.Of(designator));

    [Theory]
    [InlineData(0, "north")]
    [InlineData(22.5, "north")]
    [InlineData(23, "northeast")]
    [InlineData(90, "east")]
    [InlineData(135, "southeast")]
    [InlineData(180, "south")]
    [InlineData(225, "southwest")]
    [InlineData(-90, "west")]
    [InlineData(315, "northwest")]
    [InlineData(338, "north")]
    [InlineData(450, "east")]
    public void Compass_SaysTheNearestPoint(double degrees, string expected) => Assert.Equal(expected, Compass.Word(Compass.Nearest(degrees)));

    [Theory]
    [InlineData("X-Ray one", "xray one")]
    [InlineData("seven thirty-seven", "seven thirty seven")]
    [InlineData("two - one", "two - one")]
    [InlineData("", "")]
    public void Normalize_TakesOutWhatAVoiceStumblesOn(string text, string expected) => Assert.Equal(expected, SpokenText.Normalize(text));
}
