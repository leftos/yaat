using Xunit;

namespace Yaat.Phraseology.Tests;

/// <summary>Runways, taxiways, destination names and military routes as they are said.</summary>
public class NameWordsTests
{
    [Theory]
    [InlineData("1", "one")]
    [InlineData("01", "one")]
    [InlineData("08R", "eight right")]
    [InlineData("28l", "two eight left")]
    [InlineData("16C", "one six center")]
    [InlineData("", "")]
    public void Runway_SpellsDigitsAndSide(string input, string expected) => Assert.Equal(expected, NameWords.Runway(input));

    [Theory]
    [InlineData("B6", "bravo six")]
    [InlineData("AA", "alpha alpha")]
    [InlineData("", "")]
    public void Taxiway_SpellsEachCharacter(string input, string expected) => Assert.Equal(expected, NameWords.Taxiway(input));

    [Theory]
    [InlineData("B12", "gate", "bravo one two")]
    [InlineData("41-10", "parking", "four one dash one zero")]
    [InlineData("CARGO1", "parking", "cargo one")]
    [InlineData("SPOT7", "spot", "seven")]
    [InlineData("FDX1", "parking", "foxtrot delta xray one")]
    public void DestinationName_SaysWordsAndSpellsCodes(string name, string noun, string expected) =>
        Assert.Equal(expected, NameWords.DestinationName(name, noun));

    [Theory]
    [InlineData("KILO", true)]
    [InlineData("FDX", false)]
    [InlineData("XYZZ", false)]
    public void IsPronounceableWord_NeedsFourLettersAndAVowel(string input, bool expected) =>
        Assert.Equal(expected, NameWords.IsPronounceableWord(input));

    [Theory]
    [InlineData("CARGO1", true)]
    [InlineData("B12", false)]
    [InlineData("1 KILO", true)]
    [InlineData("", false)]
    public void ContainsPronounceableWord_LooksAtEveryLetterRun(string input, bool expected) =>
        Assert.Equal(expected, NameWords.ContainsPronounceableWord(input));

    [Theory]
    [InlineData("IR531", "i-r five thirty one")]
    [InlineData("VR52", "v-r fifty two")]
    [InlineData("VR-700", "v-r seven hundred")]
    [InlineData("IR008A", "i-r eight alpha")]
    [InlineData("XX", "XX")]
    [InlineData(" ", "")]
    public void MilitaryRoute_SaysLettersAndGroupForm(string input, string expected) => Assert.Equal(expected, NameWords.MilitaryRoute(input));
}
