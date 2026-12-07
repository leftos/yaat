using Xunit;
using Yaat.Client.Views.Map;

namespace Yaat.Client.Tests.Views.Map;

/// <summary>
/// The clock line of the Radar and Ground views: the real-world UTC time in CRC's HHmm/ss, then, with a scenario loaded, two
/// spaces and the sim clock as +HH:MM:SS.
/// </summary>
public class ClockLineTests
{
    private static readonly DateTime At152341 = new(2026, 11, 16, 15, 23, 41, DateTimeKind.Utc);

    [Fact]
    public void WithAScenario_ShowsTheZuluTime_TwoSpaces_AndTheSimClock() => Assert.Equal("1523/41  +00:42:17", ClockLine.Build(At152341, 2537));

    [Fact]
    public void WithoutAScenario_ShowsTheZuluTimeAlone() => Assert.Equal("1523/41", ClockLine.Build(At152341, null));

    [Fact]
    public void AtMidnight_PadsTheZuluTime() => Assert.Equal("0005/03", ClockLine.Build(new DateTime(2026, 11, 16, 0, 5, 3, DateTimeKind.Utc), null));

    [Theory]
    [InlineData(0, "+00:00:00")]
    [InlineData(59.9, "+00:00:59")]
    [InlineData(3600, "+01:00:00")]
    [InlineData(43509, "+12:05:09")]
    [InlineData(360000, "+100:00:00")]
    [InlineData(-5, "+00:00:00")]
    public void SimClock_IsWholeSecondsSinceFirstUnpause(double elapsedSeconds, string expected) =>
        Assert.Equal(expected, ClockLine.SimClock(elapsedSeconds));
}
