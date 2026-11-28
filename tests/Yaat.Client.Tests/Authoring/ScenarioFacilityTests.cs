using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.Tests.Authoring;

/// <summary>
/// <see cref="ScenarioFacility"/>: the facility and rating a scenario name carries in its prefix, one derivation shared
/// by the Load Scenario window's filters and the Scenario Editor's browser.
/// </summary>
public sealed class ScenarioFacilityTests
{
    [Theory]
    [InlineData("C1-OAK Tower Mix", "OAK", "C1-OAK")]
    [InlineData("S3-ZOA-NCT", "ZOA", "S3-ZOA")]
    [InlineData("ZOA Training", "Unknown", "Unknown")]
    [InlineData("s2-zoa x", "Unknown", "Unknown")]
    [InlineData("", "Unknown", "Unknown")]
    [InlineData(null, "Unknown", "Unknown")]
    public void Of_AndRatingOf_ReadTheNamePrefix(string? name, string facility, string rating)
    {
        Assert.Equal(facility, ScenarioFacility.Of(name));
        Assert.Equal(rating, ScenarioFacility.RatingOf(name));
    }
}
