using Xunit;

namespace Yaat.Sim.Tests;

/// <summary>
/// A transponder on standby or set to off sends no reply, so the target is a primary return with no beacon code or Mode C
/// (CRC ERAM Table 1 treats off/standby alike). The mode string compares in any case.
/// </summary>
public class AircraftTransponderTests
{
    [Theory]
    [InlineData("Standby", true)]
    [InlineData("standby", true)]
    [InlineData("STANDBY", true)]
    [InlineData("Off", true)]
    [InlineData("off", true)]
    [InlineData("OFF", true)]
    [InlineData("C", false)]
    [InlineData("A", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsNotReplyingMode(string? mode, bool expected) => Assert.Equal(expected, AircraftTransponder.IsNotReplyingMode(mode));

    [Theory]
    [InlineData("Standby", true)]
    [InlineData("Off", true)]
    [InlineData("off", true)]
    [InlineData("C", false)]
    public void IsNotReplying_FollowsTheMode(string mode, bool expected) =>
        Assert.Equal(expected, new AircraftTransponder { Mode = mode }.IsNotReplying);
}
