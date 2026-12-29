using Xunit;

namespace Yaat.Phraseology.Tests;

/// <summary>Single characters as they are said.</summary>
public class NatoSpellingTests
{
    [Theory]
    [InlineData('a', "alpha")]
    [InlineData('Z', "zulu")]
    [InlineData('9', "nine")]
    [InlineData('-', "-")]
    public void SpellChar_SaysLettersAndDigits(char input, string expected) => Assert.Equal(expected, NatoPhoneticAlphabet.SpellChar(input));
}
