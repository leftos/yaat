using Xunit;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests;

/// <summary>
/// A navaid's standard service volume (AIM 1-1-8 TBL 1-1-1) as the CIFP class field gives it: a terminal class reaches 25 NM,
/// a low or high one 40 NM, and a class field without one of those coverage characters is undefined. The real navaids are
/// read from the committed CIFP.
/// </summary>
public class NavaidServiceVolumeTests
{
    public NavaidServiceVolumeTests() => TestVnasData.EnsureInitialized();

    private static NavigationDatabase NavDb => NavigationDatabase.Instance;

    [Theory]
    [InlineData("VTTW ", NavaidServiceVolume.Terminal)] // VORTAC, terminal coverage
    [InlineData("VDLW ", NavaidServiceVolume.Low)] // VOR/DME, low coverage
    [InlineData("VDHW ", NavaidServiceVolume.High)] // VOR/DME, high coverage
    [InlineData("VTUW ", NavaidServiceVolume.Undefined)] // undefined coverage: no standard service volume
    [InlineData("VD", NavaidServiceVolume.Undefined)] // too short to hold a coverage character
    public void ClassFieldCoverageCharacter_ReadsAsAServiceVolume(string navClass, NavaidServiceVolume expected) =>
        Assert.Equal(expected, NavaidServiceVolumes.FromClass(false, navClass.AsSpan()));

    [Fact]
    public void NdbRecord_HasNoServiceVolume() => Assert.Equal(NavaidServiceVolume.Undefined, NavaidServiceVolumes.FromClass(true, "HW   ".AsSpan()));

    [Theory]
    [InlineData("EDW", NavaidServiceVolume.Terminal)]
    [InlineData("CCR", NavaidServiceVolume.Terminal)]
    [InlineData("ALW", NavaidServiceVolume.Low)]
    [InlineData("SFO", NavaidServiceVolume.Low)]
    [InlineData("OAK", NavaidServiceVolume.High)]
    public void RealNavaids_CarryTheirServiceVolume(string ident, NavaidServiceVolume expected) =>
        Assert.Equal(expected, NavDb.GetNavaidServiceVolume(ident));

    [Fact]
    public void UnknownNavaid_HasNoServiceVolume() => Assert.Null(NavDb.GetNavaidServiceVolume("QQQQZ"));
}
