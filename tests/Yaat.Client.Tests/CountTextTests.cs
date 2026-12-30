using Xunit;
using Yaat.Client.Services;

namespace Yaat.Client.Tests;

public class CountTextTests
{
    [Theory]
    [InlineData(0, "0 many")]
    [InlineData(1, "1 one")]
    [InlineData(2, "2 many")]
    public void Of_TakesTheSingularForOneOnly(int count, string expected) => Assert.Equal(expected, CountText.Of(count, "one", "many"));
}
