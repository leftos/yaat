using Xunit;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests.Data.Vnas;

/// <summary>
/// <see cref="ArtccConfigResolver.StarsViewingFacilities"/> on the real ZOA snapshot: a facility, then its child STARS
/// facilities (NCT's towers hold STARS positions); a facility with none, an unknown id or no config gives the facility alone.
/// </summary>
public class StarsViewingFacilitiesTests
{
    private static ArtccConfigRoot Zoa()
    {
        ArtccConfigRoot? config = TestArtccConfig.LoadZoa();
        Assert.NotNull(config);
        return config;
    }

    [Fact]
    public void Nct_IsFirst_ThenItsTowers_NotItsSiblingsOrTheCenter()
    {
        IReadOnlyList<string> ids = ArtccConfigResolver.StarsViewingFacilities(Zoa(), "NCT");

        Assert.Equal("NCT", ids[0]);
        Assert.Contains("OAK", ids);
        Assert.Contains("SFO", ids);
        Assert.DoesNotContain("O90", ids);
        Assert.DoesNotContain("FAT", ids);
        Assert.DoesNotContain("ZOA", ids);
    }

    [Fact]
    public void Fat_WithNoChildStarsFacility_IsAlone() => Assert.Equal<string>(["FAT"], ArtccConfigResolver.StarsViewingFacilities(Zoa(), "FAT"));

    [Fact]
    public void AFacilityNotInTheConfig_IsAlone() => Assert.Equal<string>(["XXX"], ArtccConfigResolver.StarsViewingFacilities(Zoa(), "XXX"));

    [Fact]
    public void ANullConfig_GivesTheFacilityAlone() => Assert.Equal<string>(["NCT"], ArtccConfigResolver.StarsViewingFacilities(null, "NCT"));
}
