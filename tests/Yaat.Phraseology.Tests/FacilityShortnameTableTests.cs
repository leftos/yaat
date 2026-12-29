using Xunit;

namespace Yaat.Phraseology.Tests;

/// <summary>A position callsign as a pilot names it.</summary>
public class FacilityShortnameTableTests
{
    [Theory]
    [InlineData("OAK_TWR", "Tower")]
    [InlineData("nct_f_app", "Approach")]
    [InlineData("OAK_CD", "Clearance")]
    [InlineData("OAK_OPS", "OAK_OPS")]
    [InlineData("", "")]
    public void From_NamesThePosition(string input, string expected) => Assert.Equal(expected, FacilityShortname.From(input));
}
