using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.Tests;

public class NoStripsReasonTests
{
    [Theory]
    [InlineData(null, NoStripsReason.NoScenario)]
    [InlineData("OAK ground", NoStripsReason.NoStripsForPosition)]
    public void ReasonFor_DependsOnWhetherAScenarioIsLoaded(string? scenarioName, NoStripsReason expected) =>
        Assert.Equal(expected, NoStrips.ReasonFor(scenarioName));
}
