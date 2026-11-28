using Xunit;
using Yaat.Sim.Data;

namespace Yaat.Sim.Tests;

/// <summary>
/// What a navaid gives, from its CIFP class field (ARINC 424 field 5.35), and the one refusal a typed command reads: a
/// radial needs a VOR, VOR/DME, VORTAC or TACAN, a distance a VOR/DME, VORTAC, TACAN or DME, a fix-radial-distance both.
/// An NDB gives neither; an RNAV fix or an airport is never refused. Real idents from the committed CIFP.
/// </summary>
public class NavaidCapabilityTests
{
    public NavaidCapabilityTests() => TestVnasData.EnsureInitialized();

    [Theory]
    [InlineData(false, "V TW", NavaidCapability.Radial)] // VCV: VOR, no DME
    [InlineData(false, "VDHW", NavaidCapability.Radial | NavaidCapability.Distance)] // OAK: VOR/DME
    [InlineData(false, "VTHW", NavaidCapability.Radial | NavaidCapability.Distance)] // SAC: VORTAC
    [InlineData(false, " TTW", NavaidCapability.Radial | NavaidCapability.Distance)] // NUQ: TACAN
    [InlineData(false, " MLW", NavaidCapability.Radial | NavaidCapability.Distance)] // military TACAN
    [InlineData(false, " DLW", NavaidCapability.Distance)] // WVI: DME
    [InlineData(false, " ITW", NavaidCapability.Distance)] // IINB: ILS/DME
    [InlineData(true, " MW ", NavaidCapability.Bearing)] // CEP: NDB, a bearing only
    public void FromClass_ReadsRadialAndDistance(bool isNdb, string navClass, NavaidCapability expected) =>
        Assert.Equal(expected, NavaidCapabilities.FromClass(isNdb, navClass));

    [Theory]
    [InlineData("VCV", NavaidCapability.Radial)]
    [InlineData("OAK", NavaidCapability.Radial | NavaidCapability.Distance)]
    [InlineData("SAC", NavaidCapability.Radial | NavaidCapability.Distance)]
    [InlineData("NUQ", NavaidCapability.Radial | NavaidCapability.Distance)]
    [InlineData("WVI", NavaidCapability.Distance)]
    [InlineData("CEP", NavaidCapability.Bearing)]
    public void GetNavaidCapability_LoadsFromTheCifp(string ident, NavaidCapability expected) =>
        Assert.Equal(expected, NavigationDatabase.Instance.GetNavaidCapability(ident));

    [Theory]
    [InlineData("SUNOL")]
    [InlineData("KOAK")]
    public void GetNavaidCapability_NotANavaid_IsNull(string ident) => Assert.Null(NavigationDatabase.Instance.GetNavaidCapability(ident));

    [Theory]
    [InlineData("VCV", null)]
    [InlineData("OAK", null)]
    [InlineData("SAC", null)]
    [InlineData("NUQ", null)]
    [InlineData("WVI", "WVI is a DME and gives no radial")]
    [InlineData("CEP", "CEP is an NDB and gives no radial")]
    [InlineData("SUNOL", null)]
    [InlineData("KOAK", null)]
    public void Refusal_Radial(string ident, string? expected) =>
        Assert.Equal(expected, NavaidCapabilities.Refusal(NavigationDatabase.Instance, ident, needsRadial: true, needsDistance: false));

    [Theory]
    [InlineData("VCV", "VCV is a VOR without DME and gives no distance")]
    [InlineData("OAK", null)]
    [InlineData("SAC", null)]
    [InlineData("NUQ", null)]
    [InlineData("WVI", null)]
    [InlineData("CEP", "CEP is an NDB and gives no distance")]
    [InlineData("SUNOL", null)]
    [InlineData("KOAK", null)]
    public void Refusal_Distance(string ident, string? expected) =>
        Assert.Equal(expected, NavaidCapabilities.Refusal(NavigationDatabase.Instance, ident, needsRadial: false, needsDistance: true));

    [Theory]
    [InlineData("VCV", "VCV is a VOR without DME and cannot define a fix-radial-distance")]
    [InlineData("OAK", null)]
    [InlineData("SAC", null)]
    [InlineData("NUQ", null)]
    [InlineData("WVI", "WVI is a DME and cannot define a fix-radial-distance")]
    [InlineData("CEP", "CEP is an NDB and cannot define a fix-radial-distance")]
    [InlineData("SUNOL", null)]
    [InlineData("KOAK", null)]
    public void Refusal_FixRadialDistance(string ident, string? expected) =>
        Assert.Equal(expected, NavaidCapabilities.Refusal(NavigationDatabase.Instance, ident, needsRadial: true, needsDistance: true));

    [Theory]
    [InlineData("VCV090010", "VCV is a VOR without DME and cannot define a fix-radial-distance")]
    [InlineData("CEP090010", "CEP is an NDB and cannot define a fix-radial-distance")]
    [InlineData("VCV090", null)]
    [InlineData("WVI090", "WVI is a DME and gives no radial")]
    [InlineData("OAK090010", null)]
    [InlineData("SUNOL090010", null)]
    [InlineData("WVI", null)]
    public void FrdRefusal_ReadsTheTokensShape(string token, string? expected) =>
        Assert.Equal(expected, NavaidCapabilities.FrdRefusal(NavigationDatabase.Instance, token));

    /// <summary>A course to or from a navaid (JRADO, JRADI) takes a radial or an NDB's bearing; a DME gives neither.</summary>
    [Theory]
    [InlineData("VCV", null)]
    [InlineData("OAK", null)]
    [InlineData("SAC", null)]
    [InlineData("NUQ", null)]
    [InlineData("CEP", null)]
    [InlineData("WVI", "WVI is a DME and gives no radial")]
    [InlineData("SUNOL", null)]
    [InlineData("KOAK", null)]
    public void CourseRefusal_TakesARadialOrABearing(string ident, string? expected) =>
        Assert.Equal(expected, NavaidCapabilities.CourseRefusal(NavigationDatabase.Instance, ident));
}
