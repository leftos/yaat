using Xunit;
using Yaat.Sim.Data.Vnas;

namespace Yaat.Sim.Tests.Data.Vnas;

/// <summary>
/// <see cref="ArtccConfigResolver.FormatStarsHandoffId"/> on the real ZOA snapshot: FAT's STARS handoff IDs give NCT the
/// number 1, so NCT's TCPs read from FAT as <c>11M</c> and <c>13Y</c>; the same string after the delta's backtick resolves
/// back through <see cref="ArtccConfigResolver.ResolveStarsHandoffCode"/> to the NCT TCP it was built from.
/// </summary>
public class StarsHandoffIdFormatTests
{
    private static ArtccConfigRoot Zoa()
    {
        ArtccConfigRoot? config = TestArtccConfig.LoadZoa();
        Assert.NotNull(config);
        return config;
    }

    [Theory]
    [InlineData(1, "M", "11M")]
    [InlineData(3, "Y", "13Y")]
    public void FatViewer_NctTcp_IsFatsHandoffNumberForNctThenTheTcp(int subset, string sectorId, string expected) =>
        Assert.Equal(expected, Zoa().FormatStarsHandoffId("FAT", "NCT", subset, sectorId));

    [Theory]
    [InlineData(1, "M")]
    [InlineData(3, "Y")]
    public void FormattedId_AfterTheDelta_ResolvesBackToTheSameNctTcp(int subset, string sectorId)
    {
        ArtccConfigRoot config = Zoa();
        string id = Assert.IsType<string>(config.FormatStarsHandoffId("FAT", "NCT", subset, sectorId));

        TrackOwner owner = Assert.IsType<TrackOwner>(config.ResolveStarsHandoffCode("FAT", "`" + id, []));

        Assert.Equal("NCT", owner.FacilityId);
        Assert.Equal(subset, owner.Subset);
        Assert.Equal(sectorId, owner.SectorId);
    }

    [Fact]
    public void TargetInTheViewersOwnFacility_HasNoHandoffId() => Assert.Null(Zoa().FormatStarsHandoffId("NCT", "NCT", 1, "M"));

    [Fact]
    public void TargetTheViewerListsNoHandoffNumberFor_HasNoHandoffId() => Assert.Null(Zoa().FormatStarsHandoffId("FAT", "SUU", 1, "N"));
}
